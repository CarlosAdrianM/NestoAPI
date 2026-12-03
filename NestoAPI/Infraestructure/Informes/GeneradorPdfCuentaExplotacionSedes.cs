using NestoAPI.Models.Informes;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;

namespace NestoAPI.Infraestructure.Informes
{
    /// <summary>
    /// Carlos 02/12/26: la cuenta de explotación por sedes en PDF, para el botón de la cinta de Nesto (como el balance). Calca el estilo de
    /// <see cref="GeneradorPdfBalance"/>: A4 vertical, las líneas importantes (MAYÚSCULAS, <c>EsTotal</c>) en negrita con borde superior y los
    /// importes N2 con «€» y signo. Los porcentajes (tanto por uno) en cursiva y gris, con un decimal. Los avisos, en un recuadro antes de la
    /// tabla y con su detalle al final. Pinta el DTO tal cual: no vuelve a consultar.
    /// </summary>
    public class GeneradorPdfCuentaExplotacionSedes
    {
        public const string NOMBRE_EMPRESA = "Nueva Visión";
        public const string TITULO = "Cuenta de explotación por sedes";
        private static readonly string[] SEDES_DEFECTO = { "Algete", "Reina", "Alcobendas" };
        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");

        /// <summary>
        /// Carlos 03/12/26: «¿se podría meter en una sola página?». Hasta este número de filas, el informe (avisos, tabla y línea del cuadre)
        /// se encoge lo justo para caber en UNA página (el SQL da 62 filas con los cursos separados). Con más, fluye en varias como antes.
        /// </summary>
        public const int MAXIMO_FILAS_EN_UNA_PAGINA = 90;

        public ByteArrayContent GenerarPdf(CuentaExplotacionSedesDTO informe)
        {
            return new ByteArrayContent(CrearDocumento(informe).GeneratePdf());
        }

        internal static IDocument CrearDocumento(CuentaExplotacionSedesDTO informe)
        {
            if (informe == null)
            {
                throw new ArgumentNullException(nameof(informe));
            }
            List<FilaCuentaExplotacionSedesDTO> filas = (informe.Filas ?? new List<FilaCuentaExplotacionSedesDTO>()).Where(f => f != null).ToList();
            List<string> avisos = (informe.Avisos ?? new List<string>()).Where(a => !string.IsNullOrWhiteSpace(a)).ToList();
            string[] sedes = informe.Sedes != null && informe.Sedes.Count == 3 ? informe.Sedes.ToArray() : SEDES_DEFECTO;
            DateTime generado = DateTime.Now;
            bool enUnaPagina = filas.Count <= MAXIMO_FILAS_EN_UNA_PAGINA;

            return Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.MarginVertical(1f, Unit.Centimetre);
                    page.MarginHorizontal(1.2f, Unit.Centimetre);
                    page.DefaultTextStyle(x => x.FontSize(8));

                    page.Header().Element(c => ComponerCabecera(c, informe));
                    page.Content().Column(contenido =>
                    {
                        // El informe en sí: avisos, tabla y cuadre. En una página si no es desmesurado (ScaleToFit lo encoge lo justo).
                        IContainer cuerpo = enUnaPagina ? contenido.Item().ScaleToFit() : contenido.Item();
                        cuerpo.Column(principal =>
                        {
                            if (avisos.Any())
                            {
                                principal.Item().PaddingBottom(8).Element(c => ComponerAvisos(c, avisos));
                            }
                            principal.Item().Element(c => ComponerTabla(c, sedes, filas));
                            if (!avisos.Any() && informe.Cuadre != null)
                            {
                                principal.Item().PaddingTop(6).Text(TextoCuadra(informe.Cuadre))
                                    .FontSize(8).Italic().FontColor(Colors.Grey.Darken1);
                            }
                        });
                        if (avisos.Any())
                        {
                            // El detalle de los avisos, aparte: no le quita sitio a la página del informe.
                            if (enUnaPagina)
                            {
                                contenido.Item().PageBreak();
                            }
                            contenido.Item().PaddingTop(14).Element(c => ComponerDetalle(c, informe, sedes));
                        }
                    });
                    page.Footer().Row(row =>
                    {
                        row.RelativeItem().Text(text =>
                        {
                            text.DefaultTextStyle(x => x.FontSize(7).FontColor(Colors.Grey.Darken1));
                            text.Span("Página ");
                            text.CurrentPageNumber();
                            text.Span(" de ");
                            text.TotalPages();
                        });
                        row.RelativeItem().AlignRight().Text($"Generado el {generado.ToString("dd/MM/yyyy HH:mm", ES)}")
                            .FontSize(7).FontColor(Colors.Grey.Darken1);
                    });
                });
            });
        }

        private static void ComponerCabecera(IContainer container, CuentaExplotacionSedesDTO informe)
        {
            container.PaddingBottom(6).Row(row =>
            {
                row.RelativeItem().Text(NOMBRE_EMPRESA).Bold().FontSize(11);
                row.RelativeItem(2).AlignCenter().Column(centro =>
                {
                    centro.Item().AlignCenter().Text(TITULO).Bold().FontSize(12);
                    centro.Item().AlignCenter().Text(Periodo(informe.FechaDesde, informe.FechaHasta)).FontSize(9);
                    if (informe.SepararCursos)
                    {
                        centro.Item().AlignCenter().Text("Con los cursos subvencionados separados del margen.")
                            .FontSize(8).Italic().FontColor(Colors.Grey.Darken1);
                    }
                });
                row.RelativeItem();
            });
        }

        internal static string Periodo(DateTime desde, DateTime hasta) =>
            $"del {desde.ToString("dd/MM/yyyy", ES)} al {hasta.ToString("dd/MM/yyyy", ES)}";

        private static void ComponerAvisos(IContainer container, List<string> avisos)
        {
            container.Border(1).BorderColor(Colors.Red.Darken1).Background(Colors.Red.Lighten5).Padding(6).Column(columna =>
            {
                columna.Spacing(3);
                columna.Item().Text("ATENCIÓN: revise estos avisos antes de usar el informe").Bold().FontColor(Colors.Red.Darken3);
                foreach (string aviso in avisos)
                {
                    columna.Item().Row(fila =>
                    {
                        fila.ConstantItem(10).Text("•").FontColor(Colors.Red.Darken3);
                        fila.RelativeItem().Text(aviso).FontColor(Colors.Red.Darken4);
                    });
                }
                columna.Item().Text("El detalle va al final del informe.").FontSize(8).Italic().FontColor(Colors.Grey.Darken2);
            });
        }

        private static void ComponerTabla(IContainer container, string[] sedes, List<FilaCuentaExplotacionSedesDTO> filas)
        {
            container.Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn();     // Concepto
                    columns.ConstantColumn(78);   // Algete
                    columns.ConstantColumn(78);   // Reina
                    columns.ConstantColumn(78);   // Alcobendas
                    columns.ConstantColumn(82);   // Total
                });

                table.Header(header =>
                {
                    header.Cell().Element(CeldaCabeceraTabla).Text("Concepto").Bold();
                    foreach (string sede in sedes)
                    {
                        header.Cell().Element(CeldaCabeceraTabla).AlignRight().Text(sede ?? string.Empty).Bold();
                    }
                    header.Cell().Element(CeldaCabeceraTabla).AlignRight().Text("Total").Bold();
                });

                foreach (FilaCuentaExplotacionSedesDTO fila in filas)
                {
                    Celda(table.Cell(), fila).Element(c => Texto(c, fila.Concepto ?? string.Empty, fila));
                    foreach (decimal? valor in new[] { fila.Algete, fila.Reina, fila.Alcobendas, fila.Total })
                    {
                        Celda(table.Cell(), fila).AlignRight().Element(c => Texto(c, FormatearValor(valor, fila), fila));
                    }
                }
            });
        }

        private static void Texto(IContainer container, string texto, FilaCuentaExplotacionSedesDTO fila)
        {
            var span = container.Text(texto);
            if (fila.EsTotal)
            {
                span.Bold();
            }
            if (fila.EsPorcentaje)
            {
                span.Italic().FontColor(Colors.Grey.Darken1);
            }
        }

        private static void ComponerDetalle(IContainer container, CuentaExplotacionSedesDTO informe, string[] sedes)
        {
            container.Column(columna =>
            {
                columna.Spacing(8);
                columna.Item().Text("Detalle de los avisos").Bold().FontSize(11);

                CuadreCuentaExplotacionSedesDTO cuadre = informe.Cuadre;
                if (cuadre != null)
                {
                    columna.Item().ShowEntire().Column(c =>
                    {
                        c.Item().Text("Cuadre con la contabilidad").Bold();
                        c.Item().Table(t =>
                        {
                            t.ColumnsDefinition(cols =>
                            {
                                cols.RelativeColumn();
                                cols.ConstantColumn(100);
                            });
                            FilaCuadre(t, "Resultado del informe (BENEFICIO/(PERDIDA) d/i)", FormatearImporte(cuadre.ResultadoInforme));
                            FilaCuadre(t, "Resultado de la contabilidad (grupos 6 y 7)", FormatearImporte(cuadre.ResultadoContabilidad));
                            FilaCuadre(t, "Diferencia", FormatearImporte(cuadre.Diferencia), true);
                        });
                        if (!string.IsNullOrWhiteSpace(cuadre.Texto))
                        {
                            c.Item().PaddingTop(2).Text(cuadre.Texto).FontSize(8)
                                .FontColor(cuadre.Cuadra ? Colors.Grey.Darken1 : Colors.Red.Darken3);
                        }
                    });
                }

                List<CuentaSinClasificarDTO> sinClasificar = (informe.CuentasSinClasificar ?? new List<CuentaSinClasificarDTO>()).Where(x => x != null).ToList();
                if (sinClasificar.Any())
                {
                    columna.Item().Text($"Cuentas con saldo sin clasificar ({sinClasificar.Count})").Bold();
                    columna.Item().Table(t =>
                    {
                        t.ColumnsDefinition(cols =>
                        {
                            cols.ConstantColumn(58);
                            cols.RelativeColumn();
                            cols.ConstantColumn(70);
                            cols.ConstantColumn(70);
                            cols.ConstantColumn(70);
                            cols.ConstantColumn(74);
                        });
                        t.Header(h =>
                        {
                            h.Cell().Element(CeldaCabeceraTabla).Text("Cuenta").Bold();
                            h.Cell().Element(CeldaCabeceraTabla).Text("Nombre").Bold();
                            foreach (string sede in sedes)
                            {
                                h.Cell().Element(CeldaCabeceraTabla).AlignRight().Text(sede ?? string.Empty).Bold();
                            }
                            h.Cell().Element(CeldaCabeceraTabla).AlignRight().Text("Total").Bold();
                        });
                        foreach (CuentaSinClasificarDTO cuenta in sinClasificar)
                        {
                            t.Cell().Element(CeldaDetalle).Text(cuenta.Cuenta ?? string.Empty);
                            t.Cell().Element(CeldaDetalle).Text(cuenta.Nombre ?? string.Empty);
                            t.Cell().Element(CeldaDetalle).AlignRight().Text(FormatearImporte(cuenta.Algete));
                            t.Cell().Element(CeldaDetalle).AlignRight().Text(FormatearImporte(cuenta.Reina));
                            t.Cell().Element(CeldaDetalle).AlignRight().Text(FormatearImporte(cuenta.Alcobendas));
                            t.Cell().Element(CeldaDetalle).AlignRight().Text(FormatearImporte(cuenta.Total)).Bold();
                        }
                    });
                }

                List<CuentaRepetidaDTO> repetidas = (informe.CuentasRepetidas ?? new List<CuentaRepetidaDTO>()).Where(x => x != null).ToList();
                if (repetidas.Any())
                {
                    columna.Item().Text($"Cuentas que entran en más de un concepto ({repetidas.Count})").Bold();
                    columna.Item().Table(t =>
                    {
                        t.ColumnsDefinition(cols =>
                        {
                            cols.ConstantColumn(58);
                            cols.RelativeColumn(2);
                            cols.ConstantColumn(36);
                            cols.ConstantColumn(74);
                            cols.RelativeColumn(3);
                        });
                        t.Header(h =>
                        {
                            h.Cell().Element(CeldaCabeceraTabla).Text("Cuenta").Bold();
                            h.Cell().Element(CeldaCabeceraTabla).Text("Nombre").Bold();
                            h.Cell().Element(CeldaCabeceraTabla).AlignRight().Text("Veces").Bold();
                            h.Cell().Element(CeldaCabeceraTabla).AlignRight().Text("Total").Bold();
                            h.Cell().Element(CeldaCabeceraTabla).Text("Conceptos").Bold();
                        });
                        foreach (CuentaRepetidaDTO cuenta in repetidas)
                        {
                            t.Cell().Element(CeldaDetalle).Text(cuenta.Cuenta ?? string.Empty);
                            t.Cell().Element(CeldaDetalle).Text(cuenta.Nombre ?? string.Empty);
                            t.Cell().Element(CeldaDetalle).AlignRight().Text(cuenta.Veces.ToString(ES));
                            t.Cell().Element(CeldaDetalle).AlignRight().Text(FormatearImporte(cuenta.Total));
                            t.Cell().Element(CeldaDetalle).Text(cuenta.Conceptos ?? string.Empty);
                        }
                    });
                }
            });
        }

        private static void FilaCuadre(TableDescriptor tabla, string etiqueta, string valor, bool destacada = false)
        {
            IContainer CeldaCuadre(IContainer c) => destacada
                ? c.BorderTop(0.75f).BorderColor(Colors.Grey.Darken1).PaddingVertical(1.5f).PaddingHorizontal(2)
                : c.PaddingVertical(1.5f).PaddingHorizontal(2);
            var textoEtiqueta = tabla.Cell().Element(CeldaCuadre).Text(etiqueta);
            var textoValor = tabla.Cell().Element(CeldaCuadre).AlignRight().Text(valor);
            if (destacada)
            {
                textoEtiqueta.Bold();
                textoValor.Bold();
            }
        }

        private static IContainer CeldaCabeceraTabla(IContainer container)
        {
            return container.BorderBottom(1).BorderColor(Colors.Grey.Darken2).PaddingVertical(3).PaddingHorizontal(2);
        }

        private static IContainer CeldaDetalle(IContainer container)
        {
            return container.BorderBottom(0.25f).BorderColor(Colors.Grey.Lighten2).PaddingVertical(1.5f).PaddingHorizontal(2).DefaultTextStyle(x => x.FontSize(8));
        }

        private static IContainer Celda(IContainer container, FilaCuentaExplotacionSedesDTO fila)
        {
            // El borde antes del relleno, para que la raya de las líneas importantes sea continua de lado a lado.
            IContainer celda = fila.EsTotal ? container.BorderTop(0.75f).BorderColor(Colors.Grey.Darken1) : container;
            return celda.PaddingVertical(1f).PaddingHorizontal(2);
        }

        /// <summary>«Cuadra con la contabilidad (resultado: X €).»: la línea discreta cuando no hay avisos.</summary>
        internal static string TextoCuadra(CuadreCuentaExplotacionSedesDTO cuadre) =>
            $"Cuadra con la contabilidad (resultado: {FormatearImporte(cuadre?.ResultadoInforme ?? 0m)}).";

        /// <summary>LA REGLA (pura) de cada celda de la tabla: porcentaje o importe según la fila.</summary>
        internal static string FormatearValor(decimal? valor, FilaCuentaExplotacionSedesDTO fila)
        {
            if (fila != null && fila.EsPorcentaje)
            {
                return FormatearPorcentaje(valor);
            }
            // Como el balance: los ceros de las líneas de detalle en blanco (menos ruido); las líneas importantes, siempre con su importe.
            if (valor.HasValue && valor.Value == 0 && !(fila?.EsTotal ?? false))
            {
                return string.Empty;
            }
            return FormatearImporte(valor);
        }

        /// <summary>Importe con separador de miles, dos decimales, signo menos y «€» (como el balance). Null, en blanco.</summary>
        internal static string FormatearImporte(decimal? valor) =>
            valor.HasValue ? valor.Value.ToString("N2", ES) + " €" : string.Empty;

        /// <summary>El porcentaje viene en tanto por uno: 0,1234 → «12,3 %». Null o cero (sede sin base), en blanco.</summary>
        internal static string FormatearPorcentaje(decimal? tantoPorUno) =>
            tantoPorUno.HasValue && tantoPorUno.Value != 0
                ? (tantoPorUno.Value * 100).ToString("N1", ES) + " %"
                : string.Empty;
    }
}
