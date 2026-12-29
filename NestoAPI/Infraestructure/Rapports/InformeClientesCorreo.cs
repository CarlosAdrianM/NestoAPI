using ClosedXML.Excel;
using Hangfire;
using NestoAPI.Infraestructure.Informes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Mail;
using System.Text;

namespace NestoAPI.Infraestructure.Rapports
{
    /// <summary>
    /// Sugerencia 1795: el informe en .xlsx (ClosedXML), en una sola hoja para filtrar y ordenar: una fila de encabezados inmovilizada con
    /// autofiltro y debajo solo datos (sin celdas combinadas, subtotales ni filas vacías).
    /// </summary>
    public class GeneradorExcelInformeClientes
    {
        internal const string FORMATO_MONEDA = "#,##0.00 \"€\"";
        internal const string FORMATO_FECHA = "dd/mm/yyyy";
        private const int FILAS_PARA_EL_ANCHO = 200;

        private enum Tipo { Texto, Numero, Moneda, Fecha }

        private sealed class Columna
        {
            public string Titulo;
            public Tipo Tipo;
            public Action<IXLCell, FilaInformeClientes> Poner;
        }

        public byte[] GenerarBytes(InformeClientes informe)
        {
            List<Columna> columnas = Columnas(informe);
            using (var libro = new XLWorkbook())
            {
                IXLWorksheet ws = libro.Worksheets.Add("Clientes");
                for (int c = 0; c < columnas.Count; c++)
                {
                    // El formato, en la columna entera y antes de escribir: cada celda lo hereda
                    if (columnas[c].Tipo == Tipo.Moneda)
                    {
                        ws.Column(c + 1).Style.NumberFormat.Format = FORMATO_MONEDA;
                    }
                    else if (columnas[c].Tipo == Tipo.Fecha)
                    {
                        ws.Column(c + 1).Style.NumberFormat.Format = FORMATO_FECHA;
                    }
                    else if (columnas[c].Tipo == Tipo.Texto)
                    {
                        ws.Column(c + 1).Style.NumberFormat.Format = "@";
                    }
                    ws.Cell(1, c + 1).Value = columnas[c].Titulo;
                }
                IXLRange cabecera = ws.Range(1, 1, 1, columnas.Count);
                cabecera.Style.Font.Bold = true;
                cabecera.Style.Fill.BackgroundColor = XLColor.LightGray;
                int fila = 2;
                foreach (FilaInformeClientes f in informe.Filas)
                {
                    for (int c = 0; c < columnas.Count; c++)
                    {
                        columnas[c].Poner(ws.Cell(fila, c + 1), f);
                    }
                    fila++;
                }
                _ = ws.Range(1, 1, Math.Max(fila - 1, 1), columnas.Count).SetAutoFilter();
                ws.SheetView.FreezeRows(1);
                _ = ws.Columns(1, columnas.Count).AdjustToContents(1, FILAS_PARA_EL_ANCHO);
                using (var memoria = new MemoryStream())
                {
                    libro.SaveAs(memoria);
                    return memoria.ToArray();
                }
            }
        }

        internal static List<string> Titulos(InformeClientes informe) => Columnas(informe).Select(c => c.Titulo).ToList();

        private static List<Columna> Columnas(InformeClientes informe)
        {
            var columnas = new List<Columna>
            {
                Codigo("Número de ficha", f => f.Cliente),
                DeTexto("Cliente", f => f.Nombre),
                DeTexto("Vendedor", f => f.Vendedor),
                Entero("Estado", f => f.Estado),
                Codigo("Contacto", f => f.Contacto),
                DeTexto("Dirección", f => f.Direccion),
                DeTexto("Código postal", f => f.CodigoPostal),
                DeTexto("Localidad", f => f.Poblacion),
                DeTexto("Provincia", f => f.Provincia)
            };
            for (int n = 0; n < informe.Annos.Length; n++)
            {
                int anno = n;
                columnas.Add(Moneda($"Venta {informe.Annos[n]}" + (n == informe.Annos.Length - 1 ? " hasta hoy" : ""), f => f.VentasAnuales[anno]));
            }
            columnas.Add(DeFecha("Fecha de creación de la ficha", f => f.FechaAlta));
            columnas.Add(Entero("Nº de visitas", f => f.Visitas));
            columnas.Add(DeFecha("Fecha de la última visita", f => f.UltimaVisita));
            columnas.Add(Entero("Nº de llamadas", f => f.Llamadas));
            columnas.Add(DeFecha("Fecha de la última llamada", f => f.UltimaLlamada));
            columnas.Add(Entero("Contactos totales", f => f.ContactosTotales));
            columnas.Add(Entero("Contactos efectivos", f => f.ContactosEfectivos));
            foreach (KeyValuePair<string, string> familia in informe.Familias)
            {
                string codigo = familia.Key;
                columnas.Add(new Columna
                {
                    // Sin venta de esa familia, la celda va vacía: son muchas columnas y casi todas serían ceros
                    Titulo = "Venta " + familia.Value,
                    Tipo = Tipo.Moneda,
                    Poner = (celda, f) =>
                    {
                        if (f.VentasFamilia.TryGetValue(codigo, out decimal venta) && venta != 0m)
                        {
                            celda.Value = venta;
                        }
                    }
                });
            }
            columnas.Add(Moneda("Venta total Unión Láser", f => f.VentaUnionLaser));
            columnas.Add(Moneda("Venta total de cursos", f => f.VentaCursos));
            columnas.Add(Moneda("Venta total de cosmética", f => f.VentaCosmetica));
            columnas.Add(Entero("Nº de pedidos introducidos", f => f.Pedidos));
            columnas.Add(Moneda("Importe total de los pedidos", f => f.ImportePedidos));
            columnas.Add(Moneda("Importe medio por pedido", f => f.ImporteMedio));
            return columnas;
        }

        private static Columna DeTexto(string titulo, Func<FilaInformeClientes, string> valor)
            => new Columna { Titulo = titulo, Tipo = Tipo.Texto, Poner = (celda, f) => PonerTexto(celda, valor(f)) };
        private static Columna Entero(string titulo, Func<FilaInformeClientes, int> valor)
            => new Columna { Titulo = titulo, Tipo = Tipo.Numero, Poner = (celda, f) => celda.Value = valor(f) };
        private static Columna Moneda(string titulo, Func<FilaInformeClientes, decimal> valor)
            => new Columna { Titulo = titulo, Tipo = Tipo.Moneda, Poner = (celda, f) => celda.Value = valor(f) };
        private static Columna DeFecha(string titulo, Func<FilaInformeClientes, DateTime?> valor) => new Columna
        {
            Titulo = titulo, Tipo = Tipo.Fecha, Poner = (celda, f) =>
            {
                DateTime? fecha = valor(f);
                if (fecha.HasValue)
                {
                    celda.Value = fecha.Value.Date;
                }
            }
        };
        /// <summary>Un código que casi siempre es un número: como número, salvo que al convertirlo dejara de ser el mismo (ceros delante, letras).</summary>
        private static Columna Codigo(string titulo, Func<FilaInformeClientes, string> valor) => new Columna
        {
            Titulo = titulo, Tipo = Tipo.Numero, Poner = (celda, f) =>
            {
                string codigo = valor(f) ?? string.Empty;
                if (int.TryParse(codigo, out int numero) && numero.ToString() == codigo)
                {
                    celda.Value = numero;
                }
                else
                {
                    PonerTexto(celda, codigo);
                }
            }
        };

        private static void PonerTexto(IXLCell celda, string texto)
        {
            if (!string.IsNullOrEmpty(texto))
            {
                celda.Value = texto;
            }
        }
    }

    /// <summary>Lo que se contesta al pedir el informe (202): se está preparando y llegará por correo.</summary>
    public class InformeClientesPedidoDTO
    {
        public string JobId { get; set; }
        public string Correo { get; set; }
        public DateTime Desde { get; set; }
        /// <summary>Último día del periodo, incluido.</summary>
        public DateTime Hasta { get; set; }
        /// <summary>De usted, para enseñarlo tal cual.</summary>
        public string Mensaje { get; set; }
    }

    /// <summary>El correo del informe, con el Excel ADJUNTO: en el escritorio remoto no se abre Excel (Carlos 23/12/26).</summary>
    public static class CorreoInformeClientes
    {
        public static string NombreFichero(DateTime hoy) => $"Informe completo de clientes – {hoy:yyyy-MM-dd}.xlsx";

        public static MailMessage Construir(InformeClientes informe, byte[] excel, string destinatario)
        {
            MailMessage mail = Base($"Informe completo de clientes del {informe.Desde:dd/MM/yyyy} al {informe.Hasta:dd/MM/yyyy}", destinatario, new[]
            {
                $"Le mandamos el informe completo de clientes: {informe.Filas.Count} {(informe.Filas.Count == 1 ? "fila" : "filas")}, una por cada contacto de la cartera.",
                $"La actividad comercial, las ventas por familia y los pedidos son del {informe.Desde:dd/MM/yyyy} al {informe.Hasta:dd/MM/yyyy}. " +
                    $"Las ventas por año no dependen de ese periodo. Todos los importes son sin IVA.",
                "Las llamadas incluyen los WhatsApp. Un contacto es efectivo si el rapport tiene comentario y no está marcado como no contactado.",
                "Si otro vendedor lleva la peluquería de un contacto, ese contacto sale una vez con cada vendedor y las ventas de peluquería van solo " +
                    "en la fila de quien la lleva: ninguna venta está repetida.",
                "Salen las fichas en cualquier estado, también las anuladas: puede filtrarlas por la columna «Estado»."
            });
            mail.Attachments.Add(new Attachment(new MemoryStream(excel), NombreFichero(informe.Hoy), GeneradorExcelFichasSinContactar.CONTENT_TYPE)
            {
                NameEncoding = Encoding.UTF8
            });
            return mail;
        }

        /// <summary>Si el informe falla, quien lo pidió tiene que enterarse: se le dijo que le llegaría.</summary>
        public static MailMessage ConstruirFallo(DateTime desde, DateTime hasta, string destinatario)
            => Base("No se ha podido preparar el informe completo de clientes", destinatario, new[]
            {
                $"No hemos podido preparar el informe completo de clientes del {desde:dd/MM/yyyy} al {hasta:dd/MM/yyyy} que ha pedido.",
                "El error ha quedado registrado. Vuelva a pedirlo dentro de un rato y, si sigue fallando, avise a Informática."
            });

        private static MailMessage Base(string asunto, string destinatario, IEnumerable<string> parrafos)
        {
            var mail = new MailMessage
            {
                From = new MailAddress(CorreoFacturacionTienda.REMITENTE, CorreoFacturacionTienda.NOMBRE_REMITENTE),
                Subject = asunto,
                IsBodyHtml = true,
                BodyEncoding = Encoding.UTF8,
                SubjectEncoding = Encoding.UTF8,
                Body = "<!DOCTYPE html><html><head><meta charset='utf-8'></head><body style='font-family: Arial, sans-serif; font-size: 14px;'>"
                    + string.Concat(parrafos.Select(p => "<p>" + System.Net.WebUtility.HtmlEncode(p) + "</p>")) + "</body></html>"
            };
            mail.To.Add(destinatario);
            return mail;
        }
    }

    /// <summary>
    /// Sugerencia 1795: el trabajo de Hangfire que prepara el informe y lo manda. Se encola al pedirlo (nunca con temporizador), en la cola de los
    /// trabajos largos, que los hace de uno en uno. Sin reintentos: un informe repetido horas después no le sirve a nadie y así no llega dos veces.
    /// </summary>
    public static class InformeClientesJobsService
    {
        public const string COLA = IndicadoresStock.IndicadoresStockJobsService.COLA;

        /// <summary><paramref name="vendedores"/> ya es el alcance de quien lo pidió (null = todos los de calle).</summary>
        [Queue(COLA)]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        public static void Enviar(string correo, List<string> vendedores, DateTime desde, DateTime hasta, DateTime hoy)
            => Enviar(LectorInformeClientesSql.DesdeConfiguracion(), new ServicioCorreoElectronico(), ex => ElmahHelper.Log(ex),
                correo, vendedores, desde, hasta, hoy);

        internal static void Enviar(ILectorInformeClientes lector, IServicioCorreoElectronico servicioCorreo, Action<Exception> registrar,
            string correo, List<string> vendedores, DateTime desde, DateTime hasta, DateTime hoy)
        {
            try
            {
                InformeClientes informe = ReglaInformeClientes.Construir(lector.Leer(vendedores, desde, hasta, hoy), desde, hasta, hoy);
                byte[] excel = new GeneradorExcelInformeClientes().GenerarBytes(informe);
                using (MailMessage mail = CorreoInformeClientes.Construir(informe, excel, correo))
                {
                    if (!servicioCorreo.EnviarCorreoSMTP(mail))
                    {
                        throw new InvalidOperationException($"No se ha podido mandar el Excel ({excel.Length / 1024} KB) a {correo}.");
                    }
                }
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Informe de clientes 1795] {ex.Message}", ex));
                try
                {
                    using (MailMessage aviso = CorreoInformeClientes.ConstruirFallo(desde, hasta, correo))
                    {
                        _ = servicioCorreo.EnviarCorreoSMTP(aviso);
                    }
                }
                catch (Exception alAvisar)
                {
                    registrar(new Exception($"[Informe de clientes 1795] Tampoco se ha podido avisar a {correo}: {alAvisar.Message}", alAvisar));
                }
                throw;
            }
        }
    }
}
