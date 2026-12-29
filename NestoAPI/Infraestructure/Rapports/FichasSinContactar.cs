using ClosedXML.Excel;
using NestoAPI.Infraestructure.Calidad.Tablero;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Rapports
{
    // Sugerencia 1776 (Sancho; Carlos 23/12/26): «¿cómo puedo sacar el listado de las no contactadas por cada vendedor de calle? … existen
    // muchas fichas llamadas y NO contactadas». Es la lista de lo que le FALTA a la «cobertura de cartera» del correo diario de rapports, y
    // Carlos pidió que CUADRE con ella: misma cartera (LectorCoberturaCarteraSql.SQL_CARTERA), misma ventana (ReglaCoberturaCartera) y misma
    // definición de contactada (rapport vigente, Estado 0, de ese mismo vendedor). Por eso, para cada vendedor, las fichas de aquí son
    // exactamente Cartera − Contactadas de la cobertura. Solo lectura.

    /// <summary>Una ficha de la cartera del vendedor con la que no ha hablado en la ventana.</summary>
    public class FichaSinContactarDTO
    {
        public string Vendedor { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public string Direccion { get; set; }
        public string CodigoPostal { get; set; }
        public string Poblacion { get; set; }
        public string Telefono { get; set; }
        /// <summary>El estado de la ficha (0 calle, 9 teléfono; otro si la lleva por grupo de producto).</summary>
        public short Estado { get; set; }
        /// <summary>La última vez que ALGUIEN habló con la clienta (rapport vigente de cualquier vendedor); null si nunca.</summary>
        public DateTime? UltimoContacto { get; set; }
        /// <summary>La última llamada o visita «no contactado» de cualquiera; null si no hay.</summary>
        public DateTime? UltimoIntento { get; set; }
        /// <summary>Cuántas veces la ha llamado o visitado ESE vendedor en la ventana sin llegar a hablar con ella.</summary>
        public int IntentosSinContactar { get; set; }
    }

    /// <summary>El resumen de un vendedor: los mismos números de la cobertura del correo de rapports.</summary>
    public class ResumenSinContactarDTO
    {
        public string Vendedor { get; set; }
        public int Cartera { get; set; }
        public int Contactadas { get; set; }
        public int SinContactar { get; set; }
        /// <summary>De las sin contactar, a cuántas ha llamado o visitado sin llegar a hablar con ellas.</summary>
        public int LlamadasSinContactar { get; set; }
        /// <summary>«158 de 196 (81 %)», el texto del correo.</summary>
        public string Cobertura { get; set; }
    }

    public class ListadoSinContactarDTO
    {
        /// <summary>Primer día de la ventana (el mes que acaba en <see cref="Hasta"/>).</summary>
        public DateTime Desde { get; set; }
        /// <summary>Último día de la ventana, incluido.</summary>
        public DateTime Hasta { get; set; }
        public List<ResumenSinContactarDTO> Vendedores { get; set; } = new List<ResumenSinContactarDTO>();
        public List<FichaSinContactarDTO> Fichas { get; set; } = new List<FichaSinContactarDTO>();
        /// <summary>Si algo impide enseñar la lista entera (de usted); null si no.</summary>
        public string Aviso { get; set; }
        /// <summary>
        /// Carlos 23/12/26: quien pide la lista ve más carteras que la suya (jefe de equipo, Dirección…), es decir, puede ser de los que reciben
        /// el correo diario de rapports. Solo para el texto del correo; no viaja en el JSON.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        public bool VeMasQueSuCartera { get; set; }
    }

    /// <summary>LA REGLA de la lista de fichas sin contactar, pura: a qué vendedores alcanza quien pregunta y el resumen.</summary>
    public static class ReglaFichasSinContactar
    {
        public const string MOTIVO_SIN_PERMISO = "No tiene permiso para ver las fichas sin contactar de ese vendedor: solo las de los suyos.";
        public const string MOTIVO_SIN_VENDEDOR = "Su usuario no tiene vendedor ni equipo: no hay cartera que enseñarle.";

        /// <summary>
        /// Los vendedores que se van a leer: null = todos (solo quien puede ver los rapports de todos, <see cref="ReglaRapportsFiltrados.PuedeVerTodos"/>).
        /// Con <paramref name="vendedorPedido"/>, solo ese, si es de su equipo o puede ver todos. Sin él, su equipo. Motivo (de usted) si no puede.
        /// </summary>
        public static (List<string> Vendedores, string Motivo) Alcance(UsuarioAccesoPedido usuario, bool puedeVerTodos, string vendedorPedido)
        {
            if (usuario == null || usuario.SinUsuario || usuario.EsClienteTienda)
            {
                return (new List<string>(), MOTIVO_SIN_PERMISO);
            }
            string pedido = vendedorPedido?.Trim();
            List<string> equipo = ReglaAccesoPedido.EquipoCompleto(usuario);
            if (!string.IsNullOrEmpty(pedido))
            {
                return puedeVerTodos || equipo.Contains(pedido, StringComparer.OrdinalIgnoreCase)
                    ? (new List<string> { pedido.ToUpperInvariant() }, null)
                    : (new List<string>(), MOTIVO_SIN_PERMISO);
            }
            if (puedeVerTodos)
            {
                return (null, null);
            }
            return equipo.Count == 0 ? (new List<string>(), MOTIVO_SIN_VENDEDOR) : (equipo, null);
        }

        /// <summary>
        /// Un resumen por vendedor con los números de la cobertura (los del correo) y, de sus fichas, a cuántas ha llamado sin contactar.
        /// <paramref name="vendedores"/> null = todos los de la cobertura.
        /// </summary>
        public static List<ResumenSinContactarDTO> Resumen(LecturaCoberturaCartera cobertura, IEnumerable<FichaSinContactarDTO> fichas, List<string> vendedores)
        {
            List<FichaSinContactarDTO> lista = (fichas ?? Enumerable.Empty<FichaSinContactarDTO>()).Where(f => f != null).ToList();
            return (cobertura?.Vendedores ?? new List<CoberturaCarteraVendedor>())
                .Where(v => v != null && v.Cartera > 0
                    && (vendedores == null || vendedores.Contains(v.Vendedor?.Trim(), StringComparer.OrdinalIgnoreCase)))
                .Select(v => new ResumenSinContactarDTO
                {
                    Vendedor = v.Vendedor?.Trim(),
                    Cartera = v.Cartera,
                    Contactadas = v.Contactadas,
                    SinContactar = v.Cartera - v.Contactadas,
                    LlamadasSinContactar = lista.Count(f => f.IntentosSinContactar > 0
                        && string.Equals(f.Vendedor?.Trim(), v.Vendedor?.Trim(), StringComparison.OrdinalIgnoreCase)),
                    Cobertura = v.Texto
                })
                .OrderBy(r => r.Vendedor, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public interface ILectorFichasSinContactar
    {
        /// <summary>Las fichas sin contactar de esos vendedores (null = todos) en la ventana que acaba en <paramref name="dia"/>.</summary>
        List<FichaSinContactarDTO> Leer(string empresa, DateTime dia, List<string> vendedores);
    }

    /// <summary>
    /// UNA consulta de solo lectura (NOLOCK): la cartera de <see cref="LectorCoberturaCarteraSql.SQL_CARTERA"/> menos las contactadas, con
    /// los datos de la ficha, el último contacto y los intentos sin contactar. Medida el 23/12/26 con dos vendedores: 95 ms.
    /// </summary>
    public class LectorFichasSinContactarSql : ILectorFichasSinContactar
    {
        internal const string NOMBRE_APLICACION = "NestoAPI (fichas sin contactar)";
        internal const int MAXIMO_VENDEDORES = 200;

        /// <summary>{0} = el filtro de vendedores («» o « AND a.Vendedor IN (@v0, @v1…)»).</summary>
        internal const string SQL_FICHAS_SIN_CONTACTAR = @"
SELECT RTRIM(a.Vendedor) AS Vendedor, RTRIM(a.Cliente) AS Cliente, RTRIM(a.Contacto) AS Contacto, RTRIM(f.Nombre) AS Nombre,
       RTRIM(f.[Dirección]) AS Direccion, RTRIM(f.CodPostal) AS CodigoPostal, RTRIM(f.[Población]) AS Poblacion, RTRIM(f.[Teléfono]) AS Telefono,
       f.Estado, u.UltimoContacto, u.UltimoIntento, i.Intentos AS IntentosSinContactar
FROM (" + LectorCoberturaCarteraSql.SQL_CARTERA + @") a
INNER JOIN Vendedores v WITH (NOLOCK) ON v.Empresa = @empresa AND v.[Número] = a.Vendedor
INNER JOIN Clientes f WITH (NOLOCK) ON f.Empresa = @empresa AND f.[Nº Cliente] = a.Cliente AND f.Contacto = a.Contacto
OUTER APPLY (SELECT MAX(CASE WHEN sc.Estado = @estadoVigente THEN sc.Fecha END) AS UltimoContacto,
                    MAX(CASE WHEN sc.Estado = @estadoNoContactado THEN sc.Fecha END) AS UltimoIntento
             FROM SeguimientoCliente sc WITH (NOLOCK)
             WHERE sc.Empresa = @empresa AND sc.[Número] = a.Cliente AND sc.Contacto = a.Contacto
               AND sc.Estado IN (@estadoVigente, @estadoNoContactado)) u
OUTER APPLY (SELECT COUNT(*) AS Intentos
             FROM SeguimientoCliente si WITH (NOLOCK)
             WHERE si.Empresa = @empresa AND si.[Número] = a.Cliente AND si.Contacto = a.Contacto AND si.Vendedor = a.Vendedor
               AND si.Estado = @estadoNoContactado AND si.Fecha >= @desde AND si.Fecha < @hasta) i
WHERE v.Estado >= 0 AND a.Vendedor <> @general{0}
  AND NOT EXISTS (SELECT 1 FROM SeguimientoCliente s WITH (NOLOCK)
                  WHERE s.Empresa = @empresa AND s.[Número] = a.Cliente AND s.Contacto = a.Contacto AND s.Vendedor = a.Vendedor
                    AND s.Estado = @estadoVigente AND s.Fecha >= @desde AND s.Fecha < @hasta)
ORDER BY RTRIM(a.Vendedor), i.Intentos DESC, u.UltimoContacto, RTRIM(f.Nombre)";

        private readonly string cadenaConexion;

        public LectorFichasSinContactarSql(string cadenaConexion)
        {
            this.cadenaConexion = cadenaConexion;
        }

        public static LectorFichasSinContactarSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new LectorFichasSinContactarSql(
                new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = NOMBRE_APLICACION }.ConnectionString);
        }

        /// <summary>El texto de la consulta con el filtro de vendedores (null = todos). Los códigos van por parámetro.</summary>
        internal static string Sql(int vendedores)
            => SQL_FICHAS_SIN_CONTACTAR.Replace("{0}", vendedores <= 0 ? string.Empty
                : " AND a.Vendedor IN (" + string.Join(", ", Enumerable.Range(0, vendedores).Select(n => "@v" + n)) + ")");

        public List<FichaSinContactarDTO> Leer(string empresa, DateTime dia, List<string> vendedores)
        {
            List<string> codigos = vendedores?.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(MAXIMO_VENDEDORES).ToList();
            var fichas = new List<FichaSinContactarDTO>();
            if (codigos != null && codigos.Count == 0)
            {
                return fichas;
            }
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(Sql(codigos?.Count ?? 0), conexion) { CommandTimeout = LectorCoberturaCarteraSql.TIMEOUT_SEGUNDOS })
            {
                LectorCoberturaCarteraSql.AnadirParametros(comando, empresa, dia);
                _ = comando.Parameters.Add(new SqlParameter("@estadoNoContactado", SqlDbType.SmallInt) { Value = ResumenRapportsDia.ESTADO_NO_CONTACTADO });
                for (int n = 0; codigos != null && n < codigos.Count; n++)
                {
                    _ = comando.Parameters.Add(new SqlParameter("@v" + n, SqlDbType.Char, 3) { Value = codigos[n] });
                }
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        fichas.Add(new FichaSinContactarDTO
                        {
                            Vendedor = Texto(r["Vendedor"]),
                            Cliente = Texto(r["Cliente"]),
                            Contacto = Texto(r["Contacto"]),
                            Nombre = Texto(r["Nombre"]),
                            Direccion = Texto(r["Direccion"]),
                            CodigoPostal = Texto(r["CodigoPostal"]),
                            Poblacion = Texto(r["Poblacion"]),
                            Telefono = Texto(r["Telefono"]),
                            Estado = r["Estado"] == DBNull.Value ? (short)0 : Convert.ToInt16(r["Estado"]),
                            UltimoContacto = r["UltimoContacto"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["UltimoContacto"]),
                            UltimoIntento = r["UltimoIntento"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["UltimoIntento"]),
                            IntentosSinContactar = r["IntentosSinContactar"] == DBNull.Value ? 0 : Convert.ToInt32(r["IntentosSinContactar"])
                        });
                    }
                }
            }
            return fichas;
        }

        private static string Texto(object valor) => valor == null || valor == DBNull.Value ? null : Convert.ToString(valor).Trim();
    }

    /// <summary>Sugerencia 1776: quién pregunta (el del TOKEN, con su equipo), su alcance y la lista con el resumen de la cobertura.</summary>
    public class ServicioFichasSinContactar
    {
        private readonly Func<IPrincipal, Task<UsuarioAccesoPedido>> resolverUsuario;
        private readonly Func<string, string, string> leerParametro;
        private readonly Func<ILectorFichasSinContactar> lectorFichas;
        private readonly Func<ILectorCoberturaCartera> lectorCobertura;
        private readonly Func<DateTime> hoy;

        public ServicioFichasSinContactar(Func<IPrincipal, Task<UsuarioAccesoPedido>> resolverUsuario, Func<string, string, string> leerParametro,
            Func<ILectorFichasSinContactar> lectorFichas, Func<ILectorCoberturaCartera> lectorCobertura, Func<DateTime> hoy = null)
        {
            this.resolverUsuario = resolverUsuario ?? throw new ArgumentNullException(nameof(resolverUsuario));
            this.leerParametro = leerParametro;
            this.lectorFichas = lectorFichas ?? throw new ArgumentNullException(nameof(lectorFichas));
            this.lectorCobertura = lectorCobertura ?? throw new ArgumentNullException(nameof(lectorCobertura));
            this.hoy = hoy ?? (() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Startup.ZonaHorariaPeninsular()).Date);
        }

        /// <summary>
        /// Los vendedores que alcanza el usuario del token (null = todos) y si ve más carteras que la suya, o por qué no (403). Lo comparte el
        /// informe completo de clientes (sugerencia 1795).
        /// </summary>
        public async Task<(List<string> Vendedores, bool VeMasQueSuCartera, string Motivo)> Alcance(IPrincipal principal, string vendedor)
        {
            UsuarioAccesoPedido usuario = await resolverUsuario(principal).ConfigureAwait(false);
            bool puedeVerTodos = ReglaRapportsFiltrados.PuedeVerTodos(usuario,
                leerParametro == null || usuario == null || usuario.SinUsuario ? (Func<string, string>)null : clave => leerParametro(usuario.Usuario, clave));
            (List<string> vendedores, string motivo) = ReglaFichasSinContactar.Alcance(usuario, puedeVerTodos, vendedor);
            return (vendedores, motivo == null && (puedeVerTodos || ReglaAccesoPedido.EquipoCompleto(usuario).Count > 1), motivo);
        }

        /// <summary>La lista (con Motivo = null) o por qué no puede verla (403).</summary>
        public async Task<(ListadoSinContactarDTO Listado, string Motivo)> Leer(IPrincipal principal, string empresa, string vendedor, DateTime? hasta)
        {
            (List<string> vendedores, bool veMas, string motivo) = await Alcance(principal, vendedor).ConfigureAwait(false);
            if (motivo != null)
            {
                return (null, motivo);
            }
            DateTime dia = (hasta ?? hoy()).Date;
            string emp = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            List<FichaSinContactarDTO> fichas = lectorFichas().Leer(emp, dia, vendedores) ?? new List<FichaSinContactarDTO>();
            LecturaCoberturaCartera cobertura = lectorCobertura().Leer(emp, dia);
            return (new ListadoSinContactarDTO
            {
                Desde = ReglaCoberturaCartera.Desde(dia),
                Hasta = dia,
                Fichas = fichas,
                Vendedores = ReglaFichasSinContactar.Resumen(cobertura, fichas, vendedores),
                VeMasQueSuCartera = veMas
            }, null);
        }
    }

    /// <summary>Sugerencia 1776: la lista en .xlsx con ClosedXML, como los demás …/Excel de la API. Hoja «Sin contactar» y hoja «Resumen».</summary>
    public class GeneradorExcelFichasSinContactar
    {
        public const string CONTENT_TYPE = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

        internal static readonly string[] COLUMNAS = { "Vendedor", "Cliente", "Contacto", "Nombre", "Dirección", "C.P.", "Población", "Teléfono",
            "Estado", "Último contacto", "Último intento sin contactar", "Llamadas sin contactar en el periodo" };
        internal static readonly string[] COLUMNAS_RESUMEN = { "Vendedor", "Cartera", "Contactadas", "Sin contactar", "De ellas, llamadas sin contactar", "Cobertura" };

        public ByteArrayContent GenerarExcel(ListadoSinContactarDTO listado)
        {
            var contenido = new ByteArrayContent(GenerarBytes(listado));
            contenido.Headers.ContentType = new MediaTypeHeaderValue(CONTENT_TYPE);
            contenido.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = $"FichasSinContactar_{(listado?.Hasta ?? DateTime.Today):yyyyMMdd}.xlsx"
            };
            return contenido;
        }

        public byte[] GenerarBytes(ListadoSinContactarDTO listado)
        {
            listado = listado ?? new ListadoSinContactarDTO();
            using (var libro = new XLWorkbook())
            {
                IXLWorksheet ws = libro.Worksheets.Add("Sin contactar");
                Cabecera(ws, COLUMNAS);
                int fila = 2;
                foreach (FichaSinContactarDTO f in listado.Fichas ?? new List<FichaSinContactarDTO>())
                {
                    int c = 1;
                    ws.Cell(fila, c++).Value = f.Vendedor ?? string.Empty;
                    ws.Cell(fila, c++).Value = f.Cliente ?? string.Empty;
                    ws.Cell(fila, c++).Value = f.Contacto ?? string.Empty;
                    ws.Cell(fila, c++).Value = f.Nombre ?? string.Empty;
                    ws.Cell(fila, c++).Value = f.Direccion ?? string.Empty;
                    ws.Cell(fila, c++).Value = f.CodigoPostal ?? string.Empty;
                    ws.Cell(fila, c++).Value = f.Poblacion ?? string.Empty;
                    ws.Cell(fila, c++).Value = f.Telefono ?? string.Empty;
                    ws.Cell(fila, c++).Value = f.Estado;
                    Fecha(ws.Cell(fila, c++), f.UltimoContacto);
                    Fecha(ws.Cell(fila, c++), f.UltimoIntento);
                    ws.Cell(fila, c++).Value = f.IntentosSinContactar;
                    fila++;
                }
                _ = ws.Columns().AdjustToContents();
                ws.SheetView.FreezeRows(1);

                IXLWorksheet resumen = libro.Worksheets.Add("Resumen");
                resumen.Cell(1, 1).Value = $"Fichas de la cartera de cada vendedor con las que no ha hablado del {listado.Desde:dd/MM/yyyy} al {listado.Hasta:dd/MM/yyyy}. " +
                    "Las llamadas «no contactado» no cuentan como contacto. Son los mismos números de la cobertura de cartera del correo diario de rapports.";
                for (int i = 0; i < COLUMNAS_RESUMEN.Length; i++)
                {
                    resumen.Cell(3, i + 1).Value = COLUMNAS_RESUMEN[i];
                }
                IXLRange cabecera = resumen.Range(3, 1, 3, COLUMNAS_RESUMEN.Length);
                cabecera.Style.Font.Bold = true;
                cabecera.Style.Fill.BackgroundColor = XLColor.LightGray;
                fila = 4;
                foreach (ResumenSinContactarDTO r in listado.Vendedores ?? new List<ResumenSinContactarDTO>())
                {
                    int c = 1;
                    resumen.Cell(fila, c++).Value = r.Vendedor ?? string.Empty;
                    resumen.Cell(fila, c++).Value = r.Cartera;
                    resumen.Cell(fila, c++).Value = r.Contactadas;
                    resumen.Cell(fila, c++).Value = r.SinContactar;
                    resumen.Cell(fila, c++).Value = r.LlamadasSinContactar;
                    resumen.Cell(fila, c++).Value = r.Cobertura ?? string.Empty;
                    fila++;
                }
                _ = resumen.Columns(2, COLUMNAS_RESUMEN.Length).AdjustToContents();

                using (var memoria = new MemoryStream())
                {
                    libro.SaveAs(memoria);
                    return memoria.ToArray();
                }
            }
        }

        private static void Cabecera(IXLWorksheet ws, string[] columnas)
        {
            for (int i = 0; i < columnas.Length; i++)
            {
                ws.Cell(1, i + 1).Value = columnas[i];
            }
            IXLRange cabecera = ws.Range(1, 1, 1, columnas.Length);
            cabecera.Style.Font.Bold = true;
            cabecera.Style.Fill.BackgroundColor = XLColor.LightGray;
        }

        private static void Fecha(IXLCell celda, DateTime? fecha)
        {
            if (fecha.HasValue)
            {
                celda.Value = fecha.Value.Date;
                celda.Style.DateFormat.Format = "dd/MM/yyyy";
            }
        }
    }

    /// <summary>Sugerencia 1776: a qué correo se ha mandado el Excel de fichas sin contactar y qué lleva.</summary>
    public class CorreoSinContactarDTO
    {
        public string Correo { get; set; }
        public DateTime Desde { get; set; }
        public DateTime Hasta { get; set; }
        public int Vendedores { get; set; }
        public int Fichas { get; set; }
    }

    /// <summary>
    /// Sugerencia 1776 (Carlos 23/12/26): Nesto corre en el escritorio remoto, donde Excel no tiene licencia, así que el Excel no se
    /// abre allí: se manda ADJUNTO al correo del usuario, como el de «Facturado en tienda» (sugerencia 648), con el resumen por
    /// vendedor en el cuerpo. El destinatario lo resuelve la misma regla (CorreoFacturacionTienda.ResolverDestinatario).
    /// </summary>
    public static class CorreoFichasSinContactar
    {
        public static string Asunto(ListadoSinContactarDTO listado)
            => $"Fichas sin contactar del {listado.Desde:dd/MM/yyyy} al {listado.Hasta:dd/MM/yyyy}";

        public static string NombreFichero(ListadoSinContactarDTO listado) => $"FichasSinContactar_{listado.Hasta:yyyyMMdd}.xlsx";

        public static System.Net.Mail.MailMessage Construir(ListadoSinContactarDTO listado, byte[] excel, string destinatario,
            UmbralesKpi umbrales = null)
        {
            if (listado == null)
            {
                throw new ArgumentNullException(nameof(listado));
            }
            var mail = new System.Net.Mail.MailMessage
            {
                From = new System.Net.Mail.MailAddress(Infraestructure.Informes.CorreoFacturacionTienda.REMITENTE,
                    Infraestructure.Informes.CorreoFacturacionTienda.NOMBRE_REMITENTE),
                Subject = Asunto(listado),
                IsBodyHtml = true,
                BodyEncoding = System.Text.Encoding.UTF8,
                SubjectEncoding = System.Text.Encoding.UTF8,
                Body = Cuerpo(listado, umbrales)
            };
            mail.To.Add(destinatario);
            mail.Attachments.Add(new System.Net.Mail.Attachment(new MemoryStream(excel), NombreFichero(listado),
                GeneradorExcelFichasSinContactar.CONTENT_TYPE));
            return mail;
        }

        /// <summary>
        /// Carlos 23/12/26: la cobertura, con la nota y el color de sus umbrales, IGUAL que en el correo diario de rapports (la misma regla y
        /// los mismos colores: ReglaCoberturaCartera y ColoresNotaKpi); sin umbrales, el texto solo. La frase que nombra el correo diario solo
        /// se le pone a quien ve más carteras que la suya: un vendedor no lo recibe.
        /// </summary>
        internal static string Cuerpo(ListadoSinContactarDTO listado, UmbralesKpi umbrales = null)
        {
            Func<string, string> h = System.Net.WebUtility.HtmlEncode;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("<!DOCTYPE html>");
            sb.AppendLine("<html><head><meta charset='utf-8'></head><body style='font-family: Arial, sans-serif; font-size: 14px;'>");
            sb.AppendLine($"<p>Le mandamos el Excel con las fichas de la cartera con las que no se ha hablado del {listado.Desde:dd/MM/yyyy} al " +
                $"{listado.Hasta:dd/MM/yyyy}. Las llamadas «no contactado» no cuentan como contacto, pero van en el Excel: cuántas lleva cada " +
                "ficha y cuándo fue la última.</p>");
            if (listado.Vendedores.Count > 0)
            {
                const string celda = "style='border: 1px solid #ccc; padding: 4px 8px;'";
                const string numero = "style='border: 1px solid #ccc; padding: 4px 8px; text-align: right;'";
                sb.AppendLine("<table style='border-collapse: collapse; font-size: 14px;'>");
                sb.AppendLine($"<tr style='background: #f0f0f0;'><th {celda}>Vendedor</th><th {celda}>Cartera</th><th {celda}>Contactadas</th>" +
                    $"<th {celda}>Sin contactar</th><th {celda}>De ellas, llamadas sin contactar</th><th {celda}>Cobertura</th></tr>");
                foreach (ResumenSinContactarDTO v in listado.Vendedores)
                {
                    sb.AppendLine($"<tr><td {celda}>{h(v.Vendedor)}</td><td {numero}>{v.Cartera}</td><td {numero}>{v.Contactadas}</td>" +
                        $"<td {numero}>{v.SinContactar}</td><td {numero}>{v.LlamadasSinContactar}</td>{CeldaCobertura(v, umbrales)}</tr>");
                }
                sb.AppendLine("</table>");
            }
            if (listado.VeMasQueSuCartera)
            {
                sb.AppendLine("<p>Son las mismas fichas que faltan en la cobertura de cartera del correo diario de rapports.</p>");
            }
            if (!string.IsNullOrWhiteSpace(listado.Aviso))
            {
                sb.AppendLine($"<p>{h(listado.Aviso)}</p>");
            }
            sb.AppendLine("</body></html>");
            return sb.ToString();
        }

        private static string CeldaCobertura(ResumenSinContactarDTO v, UmbralesKpi umbrales)
        {
            var suya = new CoberturaCarteraVendedor { Vendedor = v.Vendedor, Cartera = v.Cartera, Contactadas = v.Contactadas };
            NotaKpi? nota = ReglaCoberturaCartera.Nota(suya, umbrales);
            string texto = System.Net.WebUtility.HtmlEncode(ReglaCoberturaCartera.TextoConNota(suya, umbrales) ?? v.Cobertura ?? "");
            const string borde = "border: 1px solid #ccc; padding: 4px 8px;";
            return nota.HasValue
                ? $"<td bgcolor=\"{ColoresNotaKpi.De(nota).Fondo}\" style='{borde} {ColoresNotaKpi.EstiloSuave(nota)}font-weight:bold;white-space:nowrap;'>{texto}</td>"
                : $"<td style='{borde}'>{texto}</td>";
        }
    }
}
