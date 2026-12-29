using Elmah;
using NestoAPI.Infraestructure.Clientes.AccesoApp;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Models;
using NestoAPI.Models.Domiciliaciones;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Mail;
using System.Text;

namespace NestoAPI.Infraestructure.Domiciliaciones
{
    public class GestorDomiciliaciones
    {
        /// <summary>NestoAPI#706: referrer de Google Play del correo de domiciliaciones.</summary>
        internal const string UTM_SOURCE_CORREO_DOMICILIACION = "correo_domiciliacion";
        private const decimal TOLERANCIA_CUADRE = 0.00M;
        private readonly IServicioDomiciliaciones servicio;
        private readonly IServicioCorreoElectronico servicioCorreo;
        private readonly IGestorFacturas gestorFacturas;
        public GestorDomiciliaciones(IServicioDomiciliaciones servicio, IServicioCorreoElectronico servicioCorreo)
            : this(servicio, servicioCorreo, new GestorFacturas())
        {
        }
        public GestorDomiciliaciones(IServicioDomiciliaciones servicio, IServicioCorreoElectronico servicioCorreo, IGestorFacturas gestorFacturas)
        {
            this.servicio = servicio;
            this.servicioCorreo = servicioCorreo;
            this.gestorFacturas = gestorFacturas;
        }
        public IEnumerable<EfectoDomiciliado> EnviarCorreoDomiciliacion(DateTime dia)
        {
            ICollection<EfectoDomiciliado> efectosDomiciliados = servicio.LeerDomiciliacionesDia(dia);
            List<DomiciliacionesCliente> clientesConEfectos = AgruparPorCliente(efectosDomiciliados);

            List<MailMessage> listaCorreos = new List<MailMessage>();
            foreach (DomiciliacionesCliente cliente in clientesConEfectos)
            {
                // 29/12/26 (cliente 14040, remesa del 28/12): un correo de un cliente que no se puede montar se apunta
                // en ELMAH y NO impide el de los demás (antes, un 500 y ese día no se avisaba a nadie).
                try
                {
                    listaCorreos.Add(ConstruirCorreo(cliente, dia));
                }
                catch (Exception ex)
                {
                    try
                    {
                        ErrorLog.GetDefault(null).Log(new Error(new Exception(
                            $"[Correo de domiciliación sin enviar] Cliente {cliente.ListaEfectos.FirstOrDefault()?.Cliente}: {ex.Message}", ex)));
                    }
                    catch { }
                }
            }
            foreach (MailMessage correo in listaCorreos)
            {
                _ = servicioCorreo.EnviarCorreoSMTP(correo);
            }
            return efectosDomiciliados;
        }

        /// <summary>
        /// El correo de un cliente. Los correos de la ficha van sin saltos de línea (dos direcciones pegadas en el campo
        /// cuentan como dos); si aun así no valen como destinatario, el correo va a Administración con «[ERROR …]» en el
        /// asunto, en un mensaje NUEVO y con el correo malo ya sin saltos: un asunto con un salto de línea lanza.
        /// </summary>
        internal MailMessage ConstruirCorreo(DomiciliacionesCliente cliente, DateTime dia)
        {
            string correos = GestorFacturas.CorreosSinSaltos(cliente.Correo);
            string asunto = $"Información de cargo por domiciliación bancaria (cliente {cliente.ListaEfectos[0].Cliente})";
            MailMessage correo = new MailMessage();
            try
            {
                correo.From = new MailAddress(Constantes.Correos.CORREO_ADMON, "NUEVA VISIÓN (Administración)");
                correo.To.Add(correos);
                correo.Subject = asunto;
            }
            catch
            {
                correo = new MailMessage { From = new MailAddress(Constantes.Correos.CORREO_ADMON, "NUEVA VISIÓN (Administración)") };
                correo.To.Add(new MailAddress(Constantes.Correos.CORREO_ADMON));
                correo.Subject = $"[ERROR {correos}] {asunto}";
            }
            correo.Bcc.Add("carlosadrian@nuevavision.es");
            correo.Bcc.Add("lauramagan@nuevavision.es");
            correo.IsBodyHtml = true;
            correo.Body = GenerarCorreoDomiciliacionHTML(cliente, dia);
            AdjuntarFacturas(correo, cliente);
            return correo;
        }

        internal string GenerarCorreoDomiciliacionHTML(DomiciliacionesCliente cliente, DateTime dia)
        {
            StringBuilder s = new StringBuilder();

            _ = s.AppendLine("<!DOCTYPE html>");
            _ = s.AppendLine("<html lang='es'>");
            _ = s.AppendLine("<head>");
            _ = s.AppendLine("<meta http-equiv='Content-Type' content='text/html; charset=utf-8' />");
            _ = s.AppendLine("<meta name='viewport' content='width=device-width'>");
            _ = s.AppendLine("<title>Información de cargo por domiciliación bancaria</title>");
            _ = s.AppendLine("<style></style>");
            _ = s.AppendLine("</head>");

            _ = s.AppendLine("<body>");
            //s.AppendLine("<div id='email' style='width:600px;'>");

            //<!-- Header --> 
            _ = s.AppendLine("<table role='presentation' border='0' cellspacing='0' width='100%'>");
            _ = s.AppendLine("<tr>");
            _ = s.AppendLine("<td width=\"50%\" align='left'><img src=\"http://www.productosdeesteticaypeluqueriaprofesional.com/logofra.jpg\"></td>");
            _ = s.AppendLine("<td width=\"50%\" align='right'><img src=\"https://www.sepaesp.es/f/websepa/INF/assets/img/logo.jpg\"></td>");
            _ = s.AppendLine("</tr>");
            _ = s.AppendLine("</table>");

            //<!-- Body --> 
            if (!string.IsNullOrWhiteSpace(cliente.ListaEfectos[0].NombrePersona))
            {
                _ = s.AppendLine("<p>Buenas tardes " + cliente.ListaEfectos[0].NombrePersona + ":</p>");
            }
            else
            {
                _ = s.AppendLine("<p>Estimado cliente:</p>");
            }
            // NestoAPI#345: la remesa puede llevar efectos con cargo en fechas futuras (se
            // envían hoy al banco pero se cobran en su vencimiento) — el texto no puede
            // asumir que el vencimiento "ya ha llegado".
            _ = s.AppendLine("<p>Le informamos de que hemos enviado a su banco los siguientes efectos para que lleven a cabo la gestión de cobro:</p>");
            _ = s.AppendLine("<table role='presentation' border='0' cellspacing='0' width='100%'>");
            _ = s.AppendLine("<tr>");
            _ = s.AppendLine("<td align='left' style='border: 1px solid black;color:#333;padding:3px'>Datos de los efectos</td>");
            _ = s.AppendLine("</tr>");
            foreach (EfectoDomiciliado efecto in cliente.ListaEfectos)
            {
                _ = s.AppendLine("<tr>");
                _ = s.AppendLine("<td style='border: 1px solid black;color:#333;padding:3px'>");
                _ = s.AppendLine("<ul>");
                _ = s.AppendLine("<li>Concepto: " + efecto.Concepto + "</li>");
                _ = s.AppendLine("<li>Importe: " + efecto.Importe.ToString("c") + "</li>");
                _ = s.AppendLine("<li>IBAN: " + efecto.Iban.Enmascarado + "</li>");
                // NestoAPI#345: si el cargo es de una fecha futura (remesa que respeta los
                // vencimientos), el cliente tiene que saber CUÁNDO se le cargará.
                if (efecto.FechaVencimiento.HasValue && efecto.FechaVencimiento.Value.Date > dia.Date)
                {
                    _ = s.AppendLine("<li><strong>Fecha prevista de cargo: " +
                        efecto.FechaVencimiento.Value.ToString("dd/MM/yyyy") + "</strong></li>");
                }
                _ = s.AppendLine("</ul>");
                _ = s.AppendLine("</td>");
                _ = s.AppendLine("</tr>");
            }
            _ = s.AppendLine("</table>");
            _ = s.AppendLine("<p style=\"color: blue;\"><strong>Este es un correo automatizado y con carácter meramente informativo, para que usted pueda tener controlados los recibos que le hemos girado.</strong></p>");
            _ = s.AppendLine("<p>El tiempo que tarde el banco en cargar los recibos en su cuenta no depende de nosotros, por lo que si precisa información más exacta al respecto, le sugerimos se ponga en contacto con su oficina bancaria.</p>");
            _ = s.AppendLine("<p>Si algo de lo aquí expresado no es de su conformidad o necesita cualquier otra aclaración adicional, puede contactarnos respondiendo a este mismo correo.</p>");

            // App de clientes (09/12/26): el bloque único de la app (solo si aún no la tiene; con pase si va a una dirección de su ficha).
            // NestoAPI#706: mismo referrer de siempre (correo_domiciliacion).
            EfectoDomiciliado primero = cliente.ListaEfectos?.FirstOrDefault();
            _ = s.AppendLine(BloqueAppCorreo.Html(CorreoConBloqueApp.Domiciliacion, primero?.Empresa, primero?.Cliente, cliente.Correo));
            _ = s.AppendLine("<br/>");

            //<!-- Footer -->
            _ = s.AppendLine("<table role='presentation' border='0' cellspacing='0' width='100%'>");
            _ = s.AppendLine("</table>");
            //s.AppendLine("</div>");
            _ = s.AppendLine("</body>");



            return s.ToString();
        }

        internal List<DocumentoRelacionado> ObtenerDocumentosAdjuntar(EfectoDomiciliado efecto)
        {
            if (string.IsNullOrWhiteSpace(efecto.NumeroDocumento))
            {
                return new List<DocumentoRelacionado>();
            }

            Factura factura;
            try
            {
                factura = gestorFacturas.LeerFactura(efecto.Empresa, efecto.NumeroDocumento);
            }
            catch
            {
                return new List<DocumentoRelacionado>();
            }

            if (factura == null)
            {
                return new List<DocumentoRelacionado>();
            }

            // Caso 1: Factura simple — importe total coincide
            if (Math.Abs(factura.ImporteTotal - efecto.Importe) <= TOLERANCIA_CUADRE)
            {
                return new List<DocumentoRelacionado>
                {
                    new DocumentoRelacionado
                    {
                        NumeroDocumento = efecto.NumeroDocumento,
                        Importe = factura.ImporteTotal,
                        Descripcion = $"Factura {efecto.NumeroDocumento} por {factura.ImporteTotal:N2} €"
                    }
                };
            }

            // Caso 2: Vencimiento — algún vencimiento coincide con el importe del efecto
            if (factura.Vencimientos != null && factura.Vencimientos.Count > 0)
            {
                for (int i = 0; i < factura.Vencimientos.Count; i++)
                {
                    if (Math.Abs(factura.Vencimientos[i].Importe - efecto.Importe) <= TOLERANCIA_CUADRE)
                    {
                        return new List<DocumentoRelacionado>
                        {
                            new DocumentoRelacionado
                            {
                                NumeroDocumento = efecto.NumeroDocumento,
                                Importe = factura.Vencimientos[i].Importe,
                                Descripcion = $"Factura {efecto.NumeroDocumento} - Vencimiento {i + 1} de {factura.Vencimientos.Count} por {factura.Vencimientos[i].Importe:N2} €"
                            }
                        };
                    }
                }
            }

            // Caso 3: Liquidación — buscar documentos relacionados
            List<DocumentoRelacionado> documentosRelacionados = servicio.BuscarDocumentosRelacionados(efecto.Empresa, efecto.NOrden);
            if (documentosRelacionados != null && documentosRelacionados.Count > 0)
            {
                decimal sumaLiquidaciones = 0;
                foreach (var doc in documentosRelacionados)
                {
                    sumaLiquidaciones += doc.Importe;
                }
                if (Math.Abs(sumaLiquidaciones - efecto.Importe) <= TOLERANCIA_CUADRE)
                {
                    return documentosRelacionados;
                }
            }

            // Fallback: no cuadra nada
            return new List<DocumentoRelacionado>();
        }

        internal string GenerarTextoDocumentosAdjuntos(List<DocumentoRelacionado> documentos)
        {
            if (documentos == null || documentos.Count == 0)
            {
                return string.Empty;
            }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("<p>Documentos adjuntos:</p>");
            sb.AppendLine("<ul>");
            foreach (var doc in documentos)
            {
                sb.AppendLine($"<li>{doc.Descripcion}</li>");
            }
            sb.AppendLine("</ul>");
            return sb.ToString();
        }

        internal void AdjuntarFacturas(MailMessage correo, DomiciliacionesCliente cliente)
        {
            var documentosAdjuntados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var todosLosDocumentos = new List<DocumentoRelacionado>();

            foreach (EfectoDomiciliado efecto in cliente.ListaEfectos)
            {
                try
                {
                    List<DocumentoRelacionado> documentos = ObtenerDocumentosAdjuntar(efecto);
                    todosLosDocumentos.AddRange(documentos);

                    foreach (var doc in documentos)
                    {
                        string clave = $"{efecto.Empresa}_{doc.NumeroDocumento}";
                        if (documentosAdjuntados.Contains(clave))
                        {
                            continue;
                        }
                        // 25/11/26: ni la empresa espejo ni una serie sin descarga (GB) van adjuntas (ReglaDocumentoNoDescargable)
                        if (ReglaDocumentoNoDescargable.NoSeSirveFactura(efecto.Empresa, doc.NumeroDocumento))
                        {
                            continue;
                        }

                        Factura factura = gestorFacturas.LeerFactura(efecto.Empresa, doc.NumeroDocumento);
                        if (factura == null)
                        {
                            continue;
                        }

                        using (ByteArrayContent facturaPdf = gestorFacturas.FacturasEnPDF(new List<Factura> { factura }))
                        {
                            byte[] pdfBytes = facturaPdf.ReadAsByteArrayAsync().Result;
                            Attachment attachment = new Attachment(new MemoryStream(pdfBytes), doc.NumeroDocumento + ".pdf");
                            correo.Attachments.Add(attachment);
                            documentosAdjuntados.Add(clave);
                        }
                    }
                }
                catch (Exception ex)
                {
                    try
                    {
                        ErrorLog.GetDefault(null).Log(new Error(ex));
                    }
                    catch { }
                }
            }

            string textoDocumentos = GenerarTextoDocumentosAdjuntos(todosLosDocumentos);
            if (!string.IsNullOrEmpty(textoDocumentos))
            {
                correo.Body = correo.Body.Replace("</body>", textoDocumentos + "</body>");
            }
        }

        private List<DomiciliacionesCliente> AgruparPorCliente(ICollection<EfectoDomiciliado> efectosDomiciliados)
        {
            List<DomiciliacionesCliente> domiciliacionesClientes = new List<DomiciliacionesCliente>();
            DomiciliacionesCliente domiciliacion = new DomiciliacionesCliente();
            string ultimoCorreo = string.Empty;
            foreach (EfectoDomiciliado efecto in efectosDomiciliados.Where(e => !string.IsNullOrEmpty(e.Correo)).OrderBy(e => e.Correo))
            {
                if (string.IsNullOrEmpty(ultimoCorreo))
                {
                    ultimoCorreo = efecto.Correo;
                    domiciliacion.Correo = ultimoCorreo;
                }
                if (ultimoCorreo != efecto.Correo)
                {
                    domiciliacionesClientes.Add(domiciliacion);
                    domiciliacion = new DomiciliacionesCliente
                    {
                        Correo = efecto.Correo
                    };
                }
                domiciliacion.ListaEfectos.Add(efecto);
                ultimoCorreo = efecto.Correo;
            }
            // Sin efectos con correo (un festivo sin remesa) no hay nadie a quien escribir: antes se añadía un cliente vacío y
            // el correo reventaba en ListaEfectos[0] (ELMAH, 12/10/26).
            if (domiciliacion.ListaEfectos.Any())
            {
                domiciliacion.Correo = ultimoCorreo;
                domiciliacionesClientes.Add(domiciliacion);
            }
            return domiciliacionesClientes;
        }
    }
}