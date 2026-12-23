using NestoAPI.Models.Facturas;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;

namespace NestoAPI.Infraestructure.Facturas
{
    /// <summary>
    /// Implementación de generación de PDFs usando QuestPDF.
    /// Replica el diseño del informe RDLC Factura.rdlc
    /// </summary>
    public class GeneradorPdfFacturasQuestPdf : IGeneradorPdfFacturas
    {
        private byte[] _logoBytes;
        private bool _papelConMembrete;
        private Dictionary<string, byte[]> _imagenesProductos;

        // NestoAPI#244: sello Madrid Excelente (versión reducida oficial), recurso embebido en el
        // ensamblado y compartido con el resto de generadores de PDF (ver RecursosGraficos). Nueva
        // Visión es empresa certificada -> el sello aparece en la cabecera de todos los documentos,
        // accesorio al logo. Si no se pudiera cargar el recurso, queda null y no se pinta (nunca rompe
        // la generación del PDF).
        private static readonly byte[] _selloMadridExcelente = RecursosGraficos.SelloMadridExcelente;

        /// <summary>
        /// Etiqueta de la columna del número en el cuadro de cabecera. El número que se imprime
        /// es el de la factura solo cuando el documento ES una factura: en pedidos, notas de
        /// entrega y proformas es el número de PEDIDO, y en el albarán el del albarán (ponía
        /// "Nº Factura" fijo para todos, fallo 20/08/26).
        /// </summary>
        /// <summary>NestoAPI#522: banda de aviso del justificante provisional (bajo el cuadro de
        /// cabecera). El texto largo con cómo obtener la factura va en la nota al pie.</summary>
        internal const string AVISO_DOCUMENTO_PROVISIONAL =
            "NO ES UNA FACTURA: documento provisional a la espera del registro en VERI*FACTU. " +
            "La factura se emitirá con este mismo número en cuanto se restablezca el servicio.";

        internal static string EtiquetaNumeroDocumento(string tipoDocumento)
        {
            switch (tipoDocumento?.Trim())
            {
                case Models.Constantes.Facturas.TiposDocumento.PEDIDO:
                case Models.Constantes.Facturas.TiposDocumento.NOTA_ENTREGA:
                case Models.Constantes.Facturas.TiposDocumento.FACTURA_PROFORMA:
                    return "Nº Pedido";
                case Models.Constantes.Facturas.TiposDocumento.ALBARAN:
                    return "Nº Albarán";
                case Models.Constantes.Facturas.TiposDocumento.DOCUMENTO_PROVISIONAL:
                    // NestoAPI#522: el número es el que tendrá la factura cuando se registre, pero
                    // este documento NO es la factura: no se etiqueta como tal.
                    return "Nº Documento";
                default:
                    return "Nº Factura";
            }
        }

        public ByteArrayContent GenerarPdf(List<Factura> facturas, bool papelConMembrete = false, bool mostrarImagenes = false)
        {
            _papelConMembrete = papelConMembrete;

            var factura = facturas.FirstOrDefault();
            if (factura == null)
            {
                throw new ArgumentException("No se proporcionaron facturas para generar el PDF");
            }

            // Si usa formato ticket, generar con plantilla simplificada (sin imágenes)
            if (factura.UsaFormatoTicket)
            {
                return GenerarPdfTicket(factura);
            }

            // Para formato factura estándar, validar que tenga UrlLogo (excepto si es papel con membrete)
            if (string.IsNullOrEmpty(factura.UrlLogo) && !_papelConMembrete)
            {
                throw new InvalidOperationException(
                    $"La serie '{factura.Serie}' no tiene plantilla QuestPDF configurada. " +
                    "Debe definir UrlLogo o establecer UsaFormatoTicket=true en la clase de serie.");
            }

            CargarImagenes(factura.UrlLogo);

            // Issue #111: Cargar imágenes de productos si se solicitan
            bool mostrarColumnaImagen = mostrarImagenes || factura.MostrarImagenes;
            if (mostrarColumnaImagen)
            {
                CargarImagenesProductos(factura);
            }

            // Determinar si hay descuentos en alguna línea (NestoAPI#243: el descuento COMERCIAL,
            // sin el pronto pago, que es el que se muestra en la línea).
            bool mostrarColumnaDescuento = factura.Lineas?.Any(l => DescuentoComercial(l.Descuento, l.DescuentoPP) != 0) ?? false;

            var documento = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.MarginVertical(0.8f, Unit.Centimetre);
                    page.MarginHorizontal(0.8f, Unit.Centimetre);
                    page.DefaultTextStyle(x => x.FontSize(8));

                    page.Header().Element(c => ComponerCabecera(c, factura));
                    // NestoAPI#758: la nota de entrega / recogida tiene su propio cuerpo (texto en grande y «Recibí»).
                    if (factura.NotaEntrega != null)
                    {
                        page.Content().Element(c => ComponerContenidoNotaEntrega(c, factura));
                    }
                    else
                    {
                        page.Content().Element(c => ComponerContenido(c, factura, mostrarColumnaDescuento, mostrarColumnaImagen));
                    }
                    page.Footer().Element(c => ComponerPie(c, factura));
                });
            });

            byte[] pdfBytes = documento.GeneratePdf();
            return new ByteArrayContent(pdfBytes);
        }

        private void CargarImagenes(string urlLogo)
        {
            if (_papelConMembrete || string.IsNullOrEmpty(urlLogo))
            {
                _logoBytes = null;
                return;
            }

            using (var client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromSeconds(10);
                try
                {
                    _logoBytes = client.GetByteArrayAsync(urlLogo).GetAwaiter().GetResult();
                }
                catch
                {
                    _logoBytes = null;
                }
            }
        }

        /// <summary>
        /// Issue #111: Descarga en paralelo las imágenes de los productos de la factura.
        /// Usa timeout corto y fallback silencioso para productos sin imagen.
        /// </summary>
        private void CargarImagenesProductos(Factura factura)
        {
            _imagenesProductos = new Dictionary<string, byte[]>();

            if (factura.Lineas == null) return;

            var urlsUnicas = factura.Lineas
                .Where(l => !string.IsNullOrWhiteSpace(l.UrlImagen))
                .GroupBy(l => l.UrlImagen)
                .Select(g => new { Url = g.Key, Producto = g.First().Producto?.Trim() })
                .ToList();

            if (!urlsUnicas.Any()) return;

            // Task.Run evita deadlock por SynchronizationContext de ASP.NET
            var resultados = System.Threading.Tasks.Task.Run(async () =>
            {
                using (var client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(15);

                    var tareas = urlsUnicas.ToDictionary(
                        u => u.Producto,
                        u => client.GetByteArrayAsync(u.Url)
                    );

                    try
                    {
                        await System.Threading.Tasks.Task.WhenAll(tareas.Values);
                    }
                    catch
                    {
                        // Continuar con las imágenes que se pudieron descargar
                    }

                    return tareas;
                }
            }).GetAwaiter().GetResult();

            foreach (var tarea in resultados)
            {
                if (tarea.Value.Status == System.Threading.Tasks.TaskStatus.RanToCompletion
                    && tarea.Value.Result?.Length > 0)
                {
                    _imagenesProductos[tarea.Key] = tarea.Value.Result;
                }
            }
        }

        /// <summary>
        /// Verifactu #35: decodifica el QR (base64 de Verifacti, admite data URI) y VALIDA que sean
        /// bytes de imagen antes de dárselos a QuestPDF: un dato corrupto en BD nunca puede tumbar
        /// la impresión de la factura (si no es válido, simplemente no se pinta el QR).
        /// </summary>
        internal static byte[] DecodificarQrVerifactu(string qrBase64)
        {
            if (string.IsNullOrWhiteSpace(qrBase64))
            {
                return null;
            }
            try
            {
                string datos = qrBase64.Trim();
                int posicionBase64 = datos.IndexOf("base64,", StringComparison.OrdinalIgnoreCase);
                if (posicionBase64 >= 0)
                {
                    datos = datos.Substring(posicionBase64 + "base64,".Length);
                }
                byte[] bytes = Convert.FromBase64String(datos);
                using (var stream = new System.IO.MemoryStream(bytes))
                using (var imagen = System.Drawing.Image.FromStream(stream))
                {
                    return bytes;
                }
            }
            catch
            {
                return null;
            }
        }

        private void ComponerCabecera(IContainer container, Factura factura)
        {
            var direccionEmpresa = factura.Direcciones?.FirstOrDefault(d => d.Tipo == "Empresa");
            var direccionFiscal = factura.Direcciones?.FirstOrDefault(d => d.Tipo == "Fiscal");
            var direccionEntrega = factura.Direcciones?.FirstOrDefault(d => d.Tipo == "Entrega");

            container.Column(column =>
            {
                // ========== FILA 1: Logo + Datos empresa ==========
                // Siempre reservamos el espacio del logo para que la Razón Social quede en la misma posición
                // En papel con membrete: espacio vacío (el logo ya está preimpreso en el papel)
                // En papel blanco: imprimimos logo y datos de empresa
                column.Item().Row(row =>
                {
                    // Logo (izquierda) - tamaño igual al RDLC: 6.05cm x 3.96cm
                    // En papel membrete solo reservamos el espacio sin imprimir nada
                    if (!_papelConMembrete && _logoBytes != null && _logoBytes.Length > 0)
                    {
                        row.ConstantItem(6.05f, Unit.Centimetre).Height(3.96f, Unit.Centimetre)
                            .AlignLeft().AlignTop().Image(_logoBytes, ImageScaling.FitArea);
                    }
                    else
                    {
                        // Reservar espacio del logo (papel membrete o sin logo cargado)
                        row.ConstantItem(6.05f, Unit.Centimetre).Height(3.96f, Unit.Centimetre);
                    }

                    // Sello Madrid Excelente (NestoAPI#244): va en el HUECO entre el logo y los datos de
                    // empresa, centrado verticalmente a la altura del logo. Así es ACCESORIO (3,5 cm <
                    // 6,05 cm del logo, a su derecha) y NO aumenta la altura de la cabecera (no roba
                    // espacio a las líneas de la factura). Versión reducida oficial, proporciones intactas.
                    if (_selloMadridExcelente != null)
                    {
                        row.RelativeItem().AlignMiddle().AlignCenter()
                            .Width(3.5f, Unit.Centimetre).Image(_selloMadridExcelente, ImageScaling.FitWidth);
                    }
                    else
                    {
                        // Espacio vacío alineado con Razón Social (columna izquierda de FILA 2)
                        row.RelativeItem();
                    }

                    // Verifactu #35: QR tributario. Va en la FILA 1 (la norma pide el QR en la parte
                    // superior de la factura); 3 cm cumple el rango 30-40 mm de la Orden HAC/1177/2024
                    // y con las dos leyendas no supera la altura del logo (no roba espacio a las líneas).
                    // Solo se pinta si el modelo trae el QR (persistido + Verifacti:MostrarQrEnPdf).
                    byte[] qrVerifactu = DecodificarQrVerifactu(factura.VerifactuQrBase64);
                    if (qrVerifactu != null)
                    {
                        row.ConstantItem(3.2f, Unit.Centimetre).AlignMiddle().Column(qrCol =>
                        {
                            qrCol.Item().AlignCenter().Text("QR tributario").FontSize(6);
                            qrCol.Item().AlignCenter().Width(3f, Unit.Centimetre).Height(3f, Unit.Centimetre)
                                .Image(qrVerifactu, ImageScaling.FitArea);
                            qrCol.Item().AlignCenter().Text("VERI*FACTU").FontSize(6).SemiBold();
                        });
                    }
                    row.ConstantItem(10); // Espacio entre columnas (igual que FILA 2)

                    // Datos empresa centrados sobre Dirección de Entrega (columna derecha de FILA 2)
                    // En papel membrete no imprimimos datos de empresa (ya están en el membrete)
                    if (!_papelConMembrete && direccionEmpresa != null)
                    {
                        // AlignMiddle: centra verticalmente los datos de empresa a la altura del logo y
                        // del sello (los tres bloques de la FILA 1 quedan centrados verticalmente entre sí).
                        row.RelativeItem().AlignMiddle().AlignCenter().Column(col =>
                        {
                            col.Item().AlignCenter().Text(direccionEmpresa.Nombre).Bold().FontSize(10);
                            col.Item().AlignCenter().Text(direccionEmpresa.Direccion).FontSize(8);
                            col.Item().AlignCenter().Text(direccionEmpresa.PoblacionCompleta).FontSize(8);
                            if (!string.IsNullOrEmpty(direccionEmpresa.Telefonos))
                            {
                                col.Item().AlignCenter().Text($"Tel: {direccionEmpresa.Telefonos}").FontSize(8);
                            }
                            if (!string.IsNullOrEmpty(direccionEmpresa.Comentarios))
                            {
                                col.Item().AlignCenter().Text(direccionEmpresa.Comentarios).FontSize(7);
                            }
                        });
                    }
                    else
                    {
                        row.RelativeItem();
                    }
                });

                column.Item().PaddingVertical(5);

                // ========== FILA 2: Razón Social + Dirección Entrega ==========
                column.Item().Row(row =>
                {
                    // RAZÓN SOCIAL (izquierda)
                    row.RelativeItem().Border(1).BorderColor(Colors.Grey.Lighten1).Column(col =>
                    {
                        col.Item().Background(Colors.Grey.Lighten3).Padding(3)
                            .Text("RAZÓN SOCIAL").Bold().FontSize(8);
                        col.Item().Padding(5).Column(innerCol =>
                        {
                            if (direccionFiscal != null)
                            {
                                innerCol.Item().Text(direccionFiscal.Nombre ?? "").FontSize(9);
                                innerCol.Item().Text(direccionFiscal.Direccion ?? "").FontSize(8);
                                innerCol.Item().Text(direccionFiscal.PoblacionCompleta ?? "").FontSize(8);
                                if (!string.IsNullOrEmpty(direccionFiscal.Telefonos))
                                {
                                    innerCol.Item().Text($"Tel: {direccionFiscal.Telefonos}").FontSize(8);
                                }
                            }
                        });
                    });

                    row.ConstantItem(10); // Espacio entre cuadros

                    // DIRECCIÓN DE ENTREGA (derecha)
                    row.RelativeItem().Border(1).BorderColor(Colors.Grey.Lighten1).Column(col =>
                    {
                        col.Item().Background(Colors.Grey.Lighten3).Padding(3)
                            .Text("DIRECCIÓN DE ENTREGA").Bold().FontSize(8);
                        col.Item().Padding(5).Column(innerCol =>
                        {
                            if (direccionEntrega != null)
                            {
                                innerCol.Item().Text(direccionEntrega.Nombre ?? "").FontSize(9);
                                innerCol.Item().Text(direccionEntrega.Direccion ?? "").FontSize(8);
                                innerCol.Item().Text(direccionEntrega.PoblacionCompleta ?? "").FontSize(8);
                                if (!string.IsNullOrEmpty(direccionEntrega.Telefonos))
                                {
                                    innerCol.Item().Text($"Tel: {direccionEntrega.Telefonos}").FontSize(8);
                                }
                            }
                        });
                    });
                });

                column.Item().PaddingVertical(5);

                // ========== FILA 3: Cuadro FACTURA (ancho completo) ==========
                column.Item().Border(1).BorderColor(Colors.Grey.Lighten1).Column(col =>
                {
                    // Tipo de documento en grande (16pt como en RDLC)
                    col.Item().Background(Colors.Grey.Lighten3).Padding(5).AlignCenter()
                        .Text(TituloDocumento(factura)).Bold().FontSize(16);

                    // Tabla con encabezados y valores debajo (como en RDLC)
                    col.Item().Padding(5).Table(table =>
                    {
                        table.ColumnsDefinition(columns =>
                        {
                            columns.RelativeColumn();  // Cliente
                            columns.RelativeColumn();  // CIF/NIF
                            columns.RelativeColumn();  // Representantes
                            columns.RelativeColumn();  // Delegación
                            columns.RelativeColumn();  // Fecha
                            columns.RelativeColumn();  // Nº Factura/Pedido/Albarán (según documento)
                        });

                        // Fila de encabezados
                        table.Cell().Padding(2).Text("Cliente").SemiBold().FontSize(8);
                        table.Cell().Padding(2).Text("CIF/NIF").SemiBold().FontSize(8);
                        table.Cell().Padding(2).Text("Representantes").SemiBold().FontSize(8);
                        table.Cell().Padding(2).Text("Delegación").SemiBold().FontSize(8);
                        table.Cell().Padding(2).Text("Fecha").SemiBold().FontSize(8);
                        table.Cell().Padding(2).Text(EtiquetaNumeroDocumento(factura.TipoDocumento)).SemiBold().FontSize(8);

                        // Fila de valores
                        table.Cell().Padding(2).Text(factura.Cliente ?? "").FontSize(8);
                        table.Cell().Padding(2).Text(factura.Nif ?? "").FontSize(8);
                        table.Cell().Padding(2).Column(repCol =>
                        {
                            if (factura.Vendedores?.Any() == true)
                            {
                                foreach (var vendedor in factura.Vendedores)
                                {
                                    repCol.Item().Text(vendedor.Nombre ?? "").FontSize(8);
                                }
                            }
                        });
                        table.Cell().Padding(2).Text(factura.Delegacion ?? "").FontSize(8);
                        table.Cell().Padding(2).Text(factura.Fecha.ToString("dd/MM/yyyy")).FontSize(8);
                        table.Cell().Padding(2).Text(factura.NumeroFactura ?? "").FontSize(8);
                    });
                });

                // ========== NestoAPI#758: nota de entrega / recogida: nº de nota, bultos, teléfonos y Code128 ==========
                if (factura.NotaEntrega != null)
                {
                    column.Item().PaddingTop(3).Element(c => ComponerDatosNotaEntrega(c, factura.NotaEntrega));
                }

                // ========== NestoAPI#522: aviso del justificante provisional ==========
                // Justo debajo del cuadro, imposible de pasar por alto: este papel NO es la factura.
                // El detalle de cómo obtenerla va en la nota al pie (GestorFacturas).
                if (factura.EsDocumentoProvisional)
                {
                    column.Item().PaddingTop(3).Border(1).BorderColor(Colors.Red.Medium)
                        .Background(Colors.Red.Lighten5).Padding(4).AlignCenter()
                        .Text(AVISO_DOCUMENTO_PROVISIONAL).Bold().FontSize(10).FontColor(Colors.Red.Darken2);
                }

                // ========== Su Pedido / P.O. (Issue #58) ==========
                if (!string.IsNullOrWhiteSpace(factura.SuPedido))
                {
                    column.Item().PaddingVertical(2).PaddingHorizontal(2)
                        .Text($"Su Pedido / P.O.: {factura.SuPedido}").Bold().FontSize(9);
                }

                // ========== Comentarios del pedido (después del cuadro FACTURA) ==========
                if (!string.IsNullOrWhiteSpace(factura.Comentarios))
                {
                    column.Item().PaddingVertical(3).PaddingHorizontal(2)
                        .Text(factura.Comentarios).Bold().FontSize(10);
                }

                column.Item().PaddingVertical(3);
            });
        }

        private void ComponerContenido(IContainer container, Factura factura, bool mostrarColumnaDescuento, bool mostrarColumnaImagen = false)
        {
            container.Column(column =>
            {
                // Tabla de líneas
                column.Item().Element(c => ComponerTablaLineas(c, factura, mostrarColumnaDescuento, mostrarColumnaImagen));

                column.Item().PaddingVertical(5);

                // NestoAPI#243: si hay descuento por pronto pago, mostrar subtotal + pronto pago
                // (financiero) ANTES de la base imponible. El total y la base imponible no cambian.
                if (factura.DescuentoPP > 0m)
                {
                    column.Item().Element(c => ComponerDescuentoProntoPago(c, factura));
                    column.Item().PaddingVertical(3);
                }

                // Totales (ancho completo)
                column.Item().Element(c => ComponerTotales(c, factura));

                column.Item().PaddingVertical(5);

                // Vencimientos (ancho completo)
                if (factura.Vencimientos?.Any() == true)
                {
                    column.Item().Element(c => ComponerVencimientos(c, factura));
                }

                // Notas al pie
                if (factura.NotasAlPie?.Any() == true)
                {
                    column.Item().PaddingTop(5).Element(c => ComponerNotas(c, factura));
                }
            });
        }

        private void ComponerTablaLineas(IContainer container, Factura factura, bool mostrarColumnaDescuento, bool mostrarColumnaImagen = false)
        {
            // Calcular número total de columnas para colspan
            int totalColumnas = 5; // Base: Ref, Desc, Cant, Precio, Importe
            if (mostrarColumnaImagen) totalColumnas++;
            if (mostrarColumnaDescuento) totalColumnas++;

            container.Table(table =>
            {
                // Issue #111: Definir columnas con imagen condicional
                table.ColumnsDefinition(columns =>
                {
                    if (mostrarColumnaImagen)
                    {
                        columns.ConstantColumn(50);   // Imagen
                    }
                    if (mostrarColumnaDescuento)
                    {
                        columns.ConstantColumn(50);   // Ref.
                        columns.RelativeColumn(3);    // Descripción
                        columns.ConstantColumn(38);   // Cant.
                        columns.ConstantColumn(55);   // Precio Unitario
                        columns.ConstantColumn(42);   // Dtos.
                        columns.ConstantColumn(60);   // Importe
                    }
                    else
                    {
                        columns.ConstantColumn(mostrarColumnaImagen ? 55 : 60);   // Ref.
                        columns.RelativeColumn(3);    // Descripción
                        columns.ConstantColumn(mostrarColumnaImagen ? 40 : 45);   // Cant.
                        columns.ConstantColumn(mostrarColumnaImagen ? 60 : 65);   // Precio Unitario
                        columns.ConstantColumn(mostrarColumnaImagen ? 65 : 70);   // Importe
                    }
                });

                // Cabecera con nombres igual que RDLC - centrados verticalmente
                table.Header(header =>
                {
                    if (mostrarColumnaImagen)
                    {
                        header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Padding(3)
                            .AlignMiddle().AlignCenter().Text("").FontSize(8);
                    }
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Padding(3)
                        .AlignMiddle().Text("Ref.").Bold().FontSize(8);
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Padding(3)
                        .AlignMiddle().Text("Descripción").Bold().FontSize(8);
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Padding(3)
                        .AlignMiddle().AlignRight().Text("Cant.").Bold().FontSize(8);
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Padding(3)
                        .AlignMiddle().AlignRight().Text("Precio Unitario").Bold().FontSize(8);
                    if (mostrarColumnaDescuento)
                    {
                        header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Padding(3)
                            .AlignMiddle().AlignRight().Text("Dtos.").Bold().FontSize(8);
                    }
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Padding(3)
                        .AlignMiddle().AlignRight().Text("Importe").Bold().FontSize(8);
                });

                // Filas de líneas
                string albaranAnterior = null;
                // NestoAPI#196: en facturas multi-dirección, mostramos la dirección de entrega
                // cuando cambia el contacto (típicamente al cambiar de albarán).
                string contactoEntregaAnterior = null;
                if (factura.Lineas != null)
                {
                    foreach (var linea in factura.Lineas)
                    {
                        // Fila de albarán (si cambia) - CON línea separadora
                        if (linea.TextoAlbaran != albaranAnterior)
                        {
                            // Si no es el primer albarán, añadir línea separadora
                            if (albaranAnterior != null)
                            {
                                table.Cell().ColumnSpan((uint)totalColumnas)
                                    .BorderTop(1).BorderColor(Colors.Grey.Lighten1)
                                    .Height(1);
                            }

                            albaranAnterior = linea.TextoAlbaran;
                            table.Cell().ColumnSpan((uint)totalColumnas)
                                .PaddingVertical(3).PaddingLeft(3)
                                .Text(linea.TextoAlbaran).Bold().FontSize(8);
                        }

                        // NestoAPI#196: dirección de entrega del bloque (solo si está informada y
                        // cambia el contacto respecto a la línea anterior mostrada).
                        if (linea.DireccionEntrega != null && linea.Contacto != contactoEntregaAnterior)
                        {
                            contactoEntregaAnterior = linea.Contacto;
                            table.Cell().ColumnSpan((uint)totalColumnas)
                                .PaddingLeft(10).PaddingBottom(2)
                                .Text(ComponerTextoDireccionEntrega(linea.DireccionEntrega))
                                .Italic().FontSize(7).FontColor(Colors.Grey.Darken1);
                        }

                        // Issue #111: Columna de imagen del producto
                        if (mostrarColumnaImagen)
                        {
                            string productoKey = linea.Producto?.Trim();
                            byte[] imagenBytes = null;
                            if (productoKey != null && _imagenesProductos != null)
                            {
                                _imagenesProductos.TryGetValue(productoKey, out imagenBytes);
                            }

                            if (imagenBytes != null && imagenBytes.Length > 0)
                            {
                                table.Cell().Padding(2).AlignCenter().AlignMiddle()
                                    .Height(45).Width(45)
                                    .Image(imagenBytes, ImageScaling.FitArea);
                            }
                            else
                            {
                                table.Cell().Padding(2).Text("");
                            }
                        }

                        // Fila de producto - SIN líneas entre filas
                        // Issue #222: color de línea según estado/stock (replica lógica de Factura.rdlc)
                        string colorLinea = ColorLinea(linea.Estado, linea.Picking);
                        // NestoAPI#243: en la línea va el descuento COMERCIAL y el importe ANTES del
                        // pronto pago (subtotal). El pronto pago se muestra aparte en el pie.
                        decimal descuentoComercialLinea = DescuentoComercial(linea.Descuento, linea.DescuentoPP);
                        decimal importeLinea = ImporteAntesProntoPago(linea.Importe, linea.DescuentoPP);
                        table.Cell().Padding(2).AlignMiddle().Text(linea.Producto ?? "").FontSize(8).FontColor(colorLinea);
                        table.Cell().Padding(2).AlignMiddle().Text(linea.DescripcionCompleta ?? "").FontSize(8).FontColor(colorLinea);
                        table.Cell().Padding(2).AlignMiddle().AlignRight().Text(linea.Cantidad?.ToString() ?? "").FontSize(8).FontColor(colorLinea);
                        table.Cell().Padding(2).AlignMiddle().AlignRight().Text(linea.PrecioUnitario?.ToString("N2") ?? "").FontSize(8).FontColor(colorLinea);
                        if (mostrarColumnaDescuento)
                        {
                            table.Cell().Padding(2).AlignMiddle().AlignRight()
                                .Text(descuentoComercialLinea != 0 ? descuentoComercialLinea.ToString("P2") : "").FontSize(8).FontColor(colorLinea);
                        }
                        table.Cell().Padding(2).AlignMiddle().AlignRight().Text(importeLinea.ToString("N2")).FontSize(8).FontColor(colorLinea);
                    }
                }
            });
        }

        /// <summary>
        /// Issue #222: calcula el color de la línea según su estado de stock/picking,
        /// replicando la expresión del informe legacy Factura.rdlc:
        /// =IIF(Estado>=2 orelse Estado&lt;-1, "Black",
        ///    IIF(Estado=-1, "Red", IIF(Picking=0, "Blue", "Green")))
        /// </summary>
        /// <param name="estado">Estado de la línea (ver Constantes.EstadosLineaVenta).</param>
        /// <param name="picking">Nº de picking asignado (0 = sin asignar).</param>
        /// <returns>Color QuestPDF aplicable con .FontColor(...).</returns>
        // NestoAPI#196: compone el texto de la dirección de entrega que se imprime bajo el
        // albarán en facturas multi-dirección. Ej: "Entrega: ACME S.L. - Calle X 12, 28001 Madrid (Madrid)".
        internal static string ComponerTextoDireccionEntrega(DireccionFactura direccion)
        {
            if (direccion == null)
            {
                return string.Empty;
            }
            var partes = new List<string>();
            if (!string.IsNullOrWhiteSpace(direccion.Nombre)) partes.Add(direccion.Nombre.Trim());
            if (!string.IsNullOrWhiteSpace(direccion.Direccion)) partes.Add(direccion.Direccion.Trim());

            // Población: "CP Población (Provincia)" sin meter paréntesis/huecos vacíos cuando
            // faltan campos (PoblacionCompleta sí los metería).
            var pobPartes = new List<string>();
            if (!string.IsNullOrWhiteSpace(direccion.CodigoPostal)) pobPartes.Add(direccion.CodigoPostal.Trim());
            if (!string.IsNullOrWhiteSpace(direccion.Poblacion)) pobPartes.Add(direccion.Poblacion.Trim());
            string poblacion = string.Join(" ", pobPartes);
            if (!string.IsNullOrWhiteSpace(direccion.Provincia))
            {
                string provincia = "(" + direccion.Provincia.Trim() + ")";
                poblacion = poblacion.Length == 0 ? provincia : poblacion + " " + provincia;
            }
            if (poblacion.Length > 0) partes.Add(poblacion);

            return "Entrega: " + string.Join(" - ", partes);
        }

        // NestoAPI#243: descuento comercial de la línea = descuento total (SumaDescuentos) SIN el
        // pronto pago, para mostrarlo en la línea. (1-comercial)(1-pp) = (1-total), luego
        // comercial = 1 - (1-total)/(1-pp). Con pp=0 devuelve el total (no cambia nada).
        internal static decimal DescuentoComercial(decimal descuentoTotal, decimal descuentoPP)
            => descuentoPP > 0m && descuentoPP < 1m
                ? 1m - ((1m - descuentoTotal) / (1m - descuentoPP))
                : descuentoTotal;

        // NestoAPI#243: importe de la línea ANTES del pronto pago (subtotal comercial). La base
        // imponible (importe) ya lleva el pp aplicado; lo "deshacemos" dividiendo por (1-pp). El pie
        // resta el pronto pago para volver a la base imponible. Con pp=0 devuelve el importe tal cual.
        internal static decimal ImporteAntesProntoPago(decimal importe, decimal descuentoPP)
            => descuentoPP > 0m && descuentoPP < 1m
                ? RoundingHelper.Round(importe / (1m - descuentoPP), 2)
                : importe;

        internal static string ColorLinea(int estado, int picking)
        {
            if (estado >= 2 || estado < -1)
            {
                return Colors.Black;            // Albarán/factura o presupuesto: sin resaltado
            }
            if (estado == -1)
            {
                return Colors.Red.Medium;       // PENDIENTE: sin stock
            }
            return picking == 0
                ? Colors.Blue.Medium            // EN_CURSO sin picking: stock sin comprobar
                : Colors.Green.Medium;          // EN_CURSO con picking: servible
        }

        // NestoAPI#243: bloque "Subtotal + Pronto pago" antes de la base imponible (solo cuando hay
        // descuento por pronto pago). El importe del pronto pago se deriva como subtotal - base
        // imponible para que cuadre exactamente con la base existente (sin descuadres de redondeo).
        //
        // Por qué NO contemplamos líneas con DescuentoPP distintos en una misma factura:
        // el pronto pago procede de los PLAZOS DE PAGO de la cabecera (GestorPedidosVenta:
        // 'pedido.DescuentoPP = plazosPago.DtoProntoPago') y se propaga UNIFORME a todas las líneas
        // (setter PedidoBase.DescuentoPP). Una factura tiene unos únicos plazos de pago, luego un
        // único PP. Aun en el caso rebuscado de agrupar albaranes con PP distinto (FDM/PO), el código
        // es robusto: el IMPORTE del pie sale de subtotal - base (exacto, cubra los % que cubra) y la
        // descomposición por línea usa el DescuentoPP de cada línea; solo la ETIQUETA del % usa el
        // predominante (Factura.DescuentoPP = Max de las líneas). Total/base/contabilidad siempre OK.
        private void ComponerDescuentoProntoPago(IContainer container, Factura factura)
        {
            decimal subtotal = factura.Lineas?.Sum(l => ImporteAntesProntoPago(l.Importe, l.DescuentoPP)) ?? 0m;
            // Suplidos (23/12/26): las líneas del suplido siguen en el subtotal, así que se suman a la base para que el pronto pago
            // salga el mismo que antes, cuando iban dentro de la base al 0 %.
            decimal baseImponible = factura.Totales != null
                ? factura.Totales.Sum(t => t.BaseImponible) + factura.TotalSuplidos
                : (factura.Lineas?.Sum(l => l.Importe) ?? 0m);
            decimal importeProntoPago = subtotal - baseImponible;

            container.AlignRight().Width(260).Column(col =>
            {
                col.Item().Row(row =>
                {
                    row.RelativeItem().AlignRight().PaddingRight(8).Text("Subtotal:").FontSize(9);
                    row.ConstantItem(80).AlignRight().Text(subtotal.ToString("N2")).FontSize(9);
                });
                col.Item().Row(row =>
                {
                    row.RelativeItem().AlignRight().PaddingRight(8)
                        .Text($"Pronto pago {factura.DescuentoPP.ToString("P2")}:").FontSize(9);
                    row.ConstantItem(80).AlignRight().Text("-" + importeProntoPago.ToString("N2")).FontSize(9);
                });
            });
        }

        /// <summary>Suplidos (23/12/26): título del bloque de suplidos bajo las bases imponibles.</summary>
        internal const string TITULO_SUPLIDOS = "Suplidos (pagados en nombre y por cuenta del cliente; no forman parte de la base imponible ni llevan IVA)";

        private void ComponerTotales(IContainer container, Factura factura)
        {
            // Tabla de totales a ancho completo como en RDLC (sin columna TOTAL por fila)
            container.Table(table =>
            {
                // Todas las columnas del mismo tamaño
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn();  // Base Imponible
                    columns.RelativeColumn();  // % IVA
                    columns.RelativeColumn();  // Importe IVA
                    columns.RelativeColumn();  // % R.E.
                    columns.RelativeColumn();  // Recargo Equiv.
                });

                // Cabecera
                table.Header(header =>
                {
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten3)
                        .Padding(3).AlignMiddle().AlignRight().Text("Base Imponible").Bold().FontSize(8);
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten3)
                        .Padding(3).AlignMiddle().AlignRight().Text("% IVA").Bold().FontSize(8);
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten3)
                        .Padding(3).AlignMiddle().AlignRight().Text("Importe IVA").Bold().FontSize(8);
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten3)
                        .Padding(3).AlignMiddle().AlignRight().Text("% R.E.").Bold().FontSize(8);
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten3)
                        .Padding(3).AlignMiddle().AlignRight().Text("Recargo Equiv.").Bold().FontSize(8);
                });

                // Filas de totales por tipo de IVA
                if (factura.Totales != null)
                {
                    foreach (var total in factura.Totales)
                    {
                        table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3)
                            .AlignRight().Text(total.BaseImponible.ToString("N2")).FontSize(8);
                        table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3)
                            .AlignRight().Text((total.PorcentajeIVA * 100).ToString("N0") + "%").FontSize(8);
                        table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3)
                            .AlignRight().Text(total.ImporteIVA.ToString("N2")).FontSize(8);
                        table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3)
                            .AlignRight().Text(total.PorcentajeRecargoEquivalencia != 0
                                ? (total.PorcentajeRecargoEquivalencia * 100).ToString("N2") + "%" : "").FontSize(8);
                        table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3)
                            .AlignRight().Text(total.ImporteRecargoEquivalencia != 0
                                ? total.ImporteRecargoEquivalencia.ToString("N2") : "").FontSize(8);
                    }
                }

                // Suplidos (23/12/26): aparte de las bases, concepto e importe, sin IVA. Solo si la factura los tiene.
                if (factura.Suplidos != null && factura.Suplidos.Any())
                {
                    table.Cell().ColumnSpan(5).Border(0.5f).BorderColor(Colors.Grey.Lighten2).Background(Colors.Grey.Lighten3).Padding(3)
                        .Text(TITULO_SUPLIDOS).Bold().FontSize(8);
                    foreach (SuplidoFactura suplido in factura.Suplidos)
                    {
                        table.Cell().ColumnSpan(4).Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3)
                            .Text(suplido.Descripcion ?? string.Empty).FontSize(8);
                        table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3)
                            .AlignRight().Text(suplido.Importe.ToString("N2")).FontSize(8);
                    }
                }

                // Fila de TOTAL (único, como en RDLC)
                table.Cell().ColumnSpan(4).Border(1).BorderColor(Colors.Black).Background(Colors.Grey.Lighten4)
                    .Padding(4).AlignRight().Text("TOTAL:").Bold().FontSize(10);
                table.Cell().Border(1).BorderColor(Colors.Black).Background(Colors.Grey.Lighten4)
                    .Padding(4).AlignRight().Text(factura.ImporteTotal.ToString("C2")).Bold().FontSize(10);
            });
        }

        private void ComponerVencimientos(IContainer container, Factura factura)
        {
            // Tabla de vencimientos a ancho completo como en RDLC
            container.Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.ConstantColumn(80);    // Vencimiento
                    columns.ConstantColumn(80);    // Forma Pago
                    columns.ConstantColumn(80);    // Importe
                    columns.RelativeColumn();      // IBAN
                    columns.ConstantColumn(80);    // Situación
                });

                // Cabecera - todos centrados excepto Situación a la izquierda
                table.Header(header =>
                {
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten3)
                        .Padding(3).AlignMiddle().AlignCenter().Text("Vencimiento").Bold().FontSize(8);
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten3)
                        .Padding(3).AlignMiddle().AlignCenter().Text("Forma Pago").Bold().FontSize(8);
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten3)
                        .Padding(3).AlignMiddle().AlignCenter().Text("Importe").Bold().FontSize(8);
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten3)
                        .Padding(3).AlignMiddle().AlignCenter().Text("IBAN").Bold().FontSize(8);
                    header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten3)
                        .Padding(3).AlignMiddle().AlignLeft().Text("Situación").Bold().FontSize(8);
                });

                // Filas de vencimientos - centrados excepto Importe (derecha) y Situación (izquierda)
                foreach (var venc in factura.Vencimientos)
                {
                    table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3)
                        .AlignCenter().Text(venc.Vencimiento.ToString("dd/MM/yyyy")).FontSize(8);
                    table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3)
                        .AlignCenter().Text(venc.FormaPago ?? "").FontSize(8);
                    table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3)
                        .AlignRight().Text(venc.Importe.ToString("C2")).FontSize(8);
                    table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3)
                        .AlignCenter().Text(venc.Iban ?? "").FontSize(8);
                    table.Cell().Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3)
                        .AlignLeft().Text(venc.TextoPagado ?? "").FontSize(8);
                }
            });
        }

        /// <summary>NestoAPI#758: el título del cuadro: el de la nota («NOTA DE RECOGIDA») si lo trae; si no, el tipo de documento.</summary>
        internal static string TituloDocumento(Factura factura)
            => !string.IsNullOrWhiteSpace(factura?.NotaEntrega?.Titulo) ? factura.NotaEntrega.Titulo : factura?.TipoDocumento ?? "FACTURA";

        /// <summary>NestoAPI#758: el texto de la línea de datos de la nota (nº de nota, bultos y teléfonos).</summary>
        internal static string TextoDatosNotaEntrega(DatosNotaEntregaFactura nota)
        {
            var partes = new List<string>();
            if (nota.NumeroNota.HasValue)
            {
                partes.Add($"Nº nota: {nota.NumeroNota.Value}");
            }
            if (nota.Bultos.HasValue && nota.Bultos.Value > 0)
            {
                partes.Add($"Bultos: {nota.Bultos.Value}");
            }
            if (!string.IsNullOrWhiteSpace(nota.Telefono))
            {
                partes.Add($"Teléfono: {nota.Telefono.Trim()}");
            }
            if (!string.IsNullOrWhiteSpace(nota.Movil))
            {
                partes.Add($"Móvil: {nota.Movil.Trim()}");
            }
            return string.Join("    ", partes);
        }

        private static void ComponerDatosNotaEntrega(IContainer container, DatosNotaEntregaFactura nota)
        {
            container.Row(row =>
            {
                row.RelativeItem().AlignMiddle().Text(TextoDatosNotaEntrega(nota)).Bold().FontSize(11);
                if (!string.IsNullOrWhiteSpace(nota.CodigoBarras))
                {
                    row.ConstantItem(7f, Unit.Centimetre).AlignRight().Element(c => ComponerCode128(c, nota.CodigoBarras.Trim(), 1.2f, 40f));
                }
            });
        }

        /// <summary>
        /// NestoAPI#758: Code128 dibujado en el lienzo de QuestPDF (Skia, que ya viene con QuestPDF): una barra por tramo de
        /// <see cref="Code128.Tramos"/>, con 10 módulos en blanco a cada lado y el código en claro debajo.
        /// </summary>
        internal static void ComponerCode128(IContainer container, string codigo, float anchoModulo, float alto)
        {
            List<(bool EsBarra, int Modulos)> tramos = Code128.Tramos(codigo);
            int modulos = tramos.Sum(t => t.Modulos) + 20;
            container.Column(col =>
            {
                col.Item().Width(modulos * anchoModulo).Height(alto).Canvas((lienzo, tamano) =>
                {
                    using (var pincel = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Black, IsAntialias = false, Style = SkiaSharp.SKPaintStyle.Fill })
                    {
                        float x = 10 * anchoModulo;
                        foreach ((bool esBarra, int ancho) in tramos)
                        {
                            float w = ancho * anchoModulo;
                            if (esBarra)
                            {
                                lienzo.DrawRect(x, 0, w, alto, pincel);
                            }
                            x += w;
                        }
                    }
                });
                col.Item().Width(modulos * anchoModulo).AlignCenter().Text(codigo).FontSize(9);
            });
        }

        /// <summary>
        /// NestoAPI#758: el cuerpo de la nota de entrega / recogida: lo que lleva (productos con su cantidad), las líneas de texto
        /// en grande (lo que hay que entregar o recoger) y el «Recibí» con nombre, DNI y firma.
        /// </summary>
        private void ComponerContenidoNotaEntrega(IContainer container, Factura factura)
        {
            List<LineaFactura> productos = (factura.Lineas ?? new List<LineaFactura>()).Where(l => !string.IsNullOrWhiteSpace(l.Producto)).ToList();
            List<string> textos = (factura.Lineas ?? new List<LineaFactura>())
                .Where(l => string.IsNullOrWhiteSpace(l.Producto) && !string.IsNullOrWhiteSpace(l.Descripcion))
                .Select(l => l.Descripcion.Trim()).ToList();

            container.Column(column =>
            {
                if (productos.Any())
                {
                    column.Item().Table(table =>
                    {
                        table.ColumnsDefinition(columns =>
                        {
                            columns.ConstantColumn(2.2f, Unit.Centimetre);
                            columns.RelativeColumn();
                            columns.ConstantColumn(2f, Unit.Centimetre);
                        });
                        table.Header(header =>
                        {
                            header.Cell().Background(Colors.Grey.Lighten3).Padding(3).Text("Producto").Bold().FontSize(9);
                            header.Cell().Background(Colors.Grey.Lighten3).Padding(3).Text("Descripción").Bold().FontSize(9);
                            header.Cell().Background(Colors.Grey.Lighten3).Padding(3).AlignRight().Text("Cantidad").Bold().FontSize(9);
                        });
                        foreach (LineaFactura linea in productos)
                        {
                            table.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3).Text(linea.Producto?.Trim() ?? "").FontSize(10);
                            table.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3).Text(linea.Descripcion ?? "").FontSize(10);
                            table.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3).AlignRight().Text(linea.Cantidad.ToString()).FontSize(10);
                        }
                    });
                    column.Item().PaddingVertical(6);
                }

                foreach (string texto in textos)
                {
                    column.Item().PaddingVertical(3).Text(texto).Bold().FontSize(14);
                }

                column.Item().PaddingTop(25).Border(1).BorderColor(Colors.Grey.Medium).Padding(8).Column(recibi =>
                {
                    recibi.Item().Text("Recibí:").Bold().FontSize(11);
                    recibi.Item().PaddingTop(12).Text("Nombre: ______________________________________________").FontSize(11);
                    recibi.Item().PaddingTop(12).Text("DNI: ____________________").FontSize(11);
                    recibi.Item().PaddingTop(12).Text("Firma:").FontSize(11);
                    recibi.Item().Height(2.5f, Unit.Centimetre);
                });

                if (factura.NotasAlPie?.Any() == true)
                {
                    column.Item().PaddingTop(8).Element(c => ComponerNotas(c, factura));
                }
            });
        }

        private void ComponerNotas(IContainer container, Factura factura)
        {
            // Notas en negrita y tamaño normal (no grises)
            container.Column(column =>
            {
                foreach (var nota in factura.NotasAlPie)
                {
                    if (!string.IsNullOrEmpty(nota.Nota))
                    {
                        column.Item().Text(nota.Nota).Bold().FontSize(8);
                    }
                }
            });
        }

        private void ComponerPie(IContainer container, Factura factura)
        {
            container.Column(column =>
            {
                // Datos registrales
                if (!string.IsNullOrEmpty(factura.DatosRegistrales))
                {
                    column.Item().AlignCenter().Text(factura.DatosRegistrales).FontSize(6);
                }

                column.Item().PaddingTop(3).Row(row =>
                {
                    row.RelativeItem().AlignCenter().Text(text =>
                    {
                        text.DefaultTextStyle(x => x.FontSize(8));
                        text.Span("Página ");
                        text.CurrentPageNumber();
                        text.Span(" de ");
                        text.TotalPages();
                    });
                });
            });
        }

        #region Formato Ticket (Serie GB)

        /// <summary>
        /// Genera PDF en formato ticket para la serie GB.
        /// Formato simplificado sin logo, sin desglose de IVA, sin vencimientos.
        /// </summary>
        private ByteArrayContent GenerarPdfTicket(Factura factura)
        {
            var documento = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.MarginVertical(0.5f, Unit.Centimetre);
                    page.MarginHorizontal(1.5f, Unit.Centimetre);
                    page.DefaultTextStyle(x => x.FontSize(10).FontFamily("Georgia"));

                    page.Header().Element(c => ComponerCabeceraTicket(c, factura));
                    page.Content().Element(c => ComponerContenidoTicket(c, factura));
                    page.Footer().Element(c => ComponerPieTicket(c, factura));
                });
            });

            byte[] pdfBytes = documento.GeneratePdf();
            return new ByteArrayContent(pdfBytes);
        }

        private void ComponerCabeceraTicket(IContainer container, Factura factura)
        {
            var direccionEntrega = factura.Direcciones?.FirstOrDefault(d => d.Tipo == "Entrega");
            string tipoDocumento = factura.ImporteTotal < 0 ? "ABONO TICKET" : "TICKET";

            container.Column(column =>
            {
                column.Item().PaddingBottom(10).Row(row =>
                {
                    // Cuadro izquierdo: TICKET + datos básicos
                    row.RelativeItem().Border(1).Column(col =>
                    {
                        col.Item().Background(Colors.Grey.Lighten2).Padding(5)
                            .Text(tipoDocumento).Bold().FontSize(16);

                        col.Item().Padding(5).Row(dataRow =>
                        {
                            dataRow.RelativeItem().Column(labelCol =>
                            {
                                labelCol.Item().Text("Cliente").FontSize(9);
                                labelCol.Item().Text(factura.Cliente ?? "").FontSize(10);
                            });
                            dataRow.RelativeItem().Column(labelCol =>
                            {
                                labelCol.Item().Text("Fecha").FontSize(9);
                                labelCol.Item().Text(factura.Fecha.ToString("dd/MM/yy")).FontSize(10);
                            });
                            dataRow.RelativeItem().Column(labelCol =>
                            {
                                labelCol.Item().Text("Nº Ticket").FontSize(9);
                                labelCol.Item().Text(factura.NumeroFactura ?? "").FontSize(10);
                            });
                        });
                    });

                    row.ConstantItem(10); // Espacio

                    // Cuadro derecho: Dirección de entrega
                    row.RelativeItem().Border(1).Column(col =>
                    {
                        col.Item().Padding(3).Text("DIRECCIÓN:").Bold().FontSize(6).FontColor(Colors.Grey.Darken1);

                        if (direccionEntrega != null)
                        {
                            col.Item().PaddingHorizontal(5).Column(innerCol =>
                            {
                                innerCol.Item().Text(direccionEntrega.Nombre ?? "").FontSize(10);
                                innerCol.Item().Text(direccionEntrega.Direccion ?? "").FontSize(10);
                                innerCol.Item().Text(direccionEntrega.PoblacionCompleta ?? "").FontSize(10);
                                if (!string.IsNullOrEmpty(direccionEntrega.Telefonos))
                                {
                                    innerCol.Item().Text(direccionEntrega.Telefonos).FontSize(10);
                                }
                                if (!string.IsNullOrEmpty(direccionEntrega.Comentarios))
                                {
                                    innerCol.Item().Text(direccionEntrega.Comentarios).FontSize(10);
                                }
                            });
                        }
                    });
                });

                // ========== Su Pedido / P.O. en tickets (Issue #58) ==========
                if (!string.IsNullOrWhiteSpace(factura.SuPedido))
                {
                    column.Item().PaddingHorizontal(2)
                        .Text($"Su Pedido / P.O.: {factura.SuPedido}").Bold().FontSize(8);
                }
            });
        }

        private void ComponerContenidoTicket(IContainer container, Factura factura)
        {
            container.Column(column =>
            {
                // Tabla de líneas (sin columna Producto, sin filas de albarán)
                column.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn(3);    // Nombre del Producto
                        columns.ConstantColumn(50);   // Unidades
                        columns.ConstantColumn(60);   // Precio
                        columns.ConstantColumn(45);   // Desc.
                        columns.ConstantColumn(65);   // Total
                    });

                    // Cabecera
                    table.Header(header =>
                    {
                        header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten2)
                            .Padding(3).AlignMiddle().Text("Nombre del Producto").Bold().FontSize(8);
                        header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten2)
                            .Padding(3).AlignMiddle().AlignRight().Text("Unidades").Bold().FontSize(8);
                        header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten2)
                            .Padding(3).AlignMiddle().AlignRight().Text("Precio").Bold().FontSize(8);
                        header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten2)
                            .Padding(3).AlignMiddle().AlignRight().Text("Desc.").Bold().FontSize(8);
                        header.Cell().Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten2)
                            .Padding(3).AlignMiddle().AlignRight().Text("Total").Bold().FontSize(8);
                    });

                    // Filas de líneas (sin separador de albarán)
                    if (factura.Lineas != null)
                    {
                        foreach (var linea in factura.Lineas)
                        {
                            // Fila de producto (sin columna de código de producto)
                            table.Cell().Padding(2).Text(linea.DescripcionCompleta ?? "").FontSize(8);
                            table.Cell().Padding(2).AlignRight().Text(linea.Cantidad?.ToString() ?? "").FontSize(8);
                            table.Cell().Padding(2).AlignRight().Text(linea.PrecioUnitario?.ToString("N2") ?? "").FontSize(8);
                            table.Cell().Padding(2).AlignRight()
                                .Text(linea.Descuento != 0 ? linea.Descuento.ToString("P2") : "").FontSize(8);
                            table.Cell().Padding(2).AlignRight().Text(linea.Importe.ToString("N2")).FontSize(8);
                        }
                    }
                });

                column.Item().PaddingVertical(10);

                // Importe Total (a la derecha)
                column.Item().AlignRight().Width(200).Column(totalCol =>
                {
                    totalCol.Item().Border(1).Background(Colors.Grey.Lighten2)
                        .Padding(5).AlignCenter()
                        .Text("Importe Total Ticket").Bold().FontSize(10);
                    totalCol.Item().Border(1).Padding(5).AlignCenter()
                        .Text(factura.ImporteTotal.ToString("N2") + " €").Bold().FontSize(14);
                });

                column.Item().PaddingVertical(10);

                // Texto de pago al contado
                column.Item().AlignCenter()
                    .Text("PAGO AL CONTADO OBLIGATORIO AL MOMENTO DE LA ENTREGA").Bold().FontSize(10);

                // Notas al pie
                if (factura.NotasAlPie?.Any() == true)
                {
                    column.Item().PaddingTop(10).Column(notasCol =>
                    {
                        foreach (var nota in factura.NotasAlPie)
                        {
                            if (!string.IsNullOrEmpty(nota.Nota))
                            {
                                notasCol.Item().Text(nota.Nota).Bold().FontSize(8);
                            }
                        }
                    });
                }

                // Comentarios (ruta) del pedido (Issue #212): en GB se muestran abajo y a la
                // izquierda, a diferencia de NV donde salen tras el cuadro FACTURA. No confundir con
                // el comentario de la dirección de entrega (ese sale en la cabecera del ticket).
                if (!string.IsNullOrWhiteSpace(factura.Comentarios))
                {
                    column.Item().PaddingTop(10).AlignLeft()
                        .Text(factura.Comentarios).Bold().FontSize(9);
                }
            });
        }

        private void ComponerPieTicket(IContainer container, Factura factura)
        {
            container.Column(column =>
            {
                if (!string.IsNullOrEmpty(factura.DatosRegistrales))
                {
                    column.Item().AlignCenter().Text(factura.DatosRegistrales).FontSize(8);
                }
            });
        }

        #endregion
    }
}
