using ClosedXML.Excel;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;

namespace NestoAPI.Infraestructure.Club
{
    // ------------------------------------------------------------------------------------------------------------------
    // NestoAPI#918 (14/12/26): lo que necesita la pantalla «Club Oro y Platino» de Nesto (corte 3) además de lo que ya había.
    // Todo ADITIVO; la documentación, en docs/claude/club-oro-platino.md («La pantalla de Nesto»).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>EL periodo de compras del club, el mismo para la foto nocturna y el desglose de una clienta. Pura.</summary>
    public static class ReglaPeriodoClub
    {
        /// <summary>[hoy − 12 meses, hoy): hoy no cuenta (la foto se hace de noche con lo facturado hasta ayer).</summary>
        public static (DateTime Desde, DateTime Hasta) Compras(DateTime momento)
        {
            DateTime hasta = momento.Date;
            return (hasta.AddMonths(-ParametrosClub.MESES_COMPRAS), hasta);
        }
    }

    /// <summary>El desglose de compras de una clienta a partir de lo leído. Pura.</summary>
    public static class ReglaDesgloseComprasClub
    {
        public static ComprasClientaClubDTO Construir(DesgloseComprasClub desglose, IReadOnlyList<string> fichas, string titular, DateTime desde,
            DateTime hasta, ParametrosClub p, FotoClientaClub fila, MiembroClub miembro)
        {
            desglose = desglose ?? new DesgloseComprasClub();
            p = p ?? new ParametrosClub();
            List<CompraMesFichaClub> compras = desglose.Compras ?? new List<CompraMesFichaClub>();
            List<ImpagadoClubDTO> impagados = (desglose.Impagados ?? new List<ImpagadoClubDTO>()).OrderByDescending(i => i.Fecha).ToList();
            decimal total = compras.Sum(c => c.Compras);
            var dto = new ComprasClientaClubDTO
            {
                Titular = titular,
                Nombre = fila?.Nombre ?? desglose.Nombre,
                Poblacion = desglose.Poblacion,
                Vendedor = fila?.Vendedor ?? desglose.Vendedor,
                NombreVendedor = fila?.NombreVendedor ?? desglose.NombreVendedor,
                Aprobador = fila?.Aprobador ?? ReglaAprobadorClub.De(desglose.EstadoVendedor),
                NivelActual = miembro == null ? null : ReglaNivelClub.Texto(miembro.Nivel),
                NivelPorCompras = ReglaNivelClub.Texto(ReglaNivelClub.PorCompras(total, p)),
                MinimoPlatino = p.MinimoPlatino,
                MinimoOro = p.MinimoOro,
                Desde = desde.Date,
                Hasta = hasta.Date.AddDays(-1),
                Compras12Meses = total,
                AparatosExcluidos = compras.Sum(c => c.Aparatos),
                Impagados = impagados,
                MesesImpagados = p.MesesImpagados,
                ImpagadosSinLiquidar = impagados.Count(i => i.SinLiquidar),
                ImpagadosSalida = p.ImpagadosSalida
            };
            DateTime ultimoDia = hasta.Date.AddDays(-1);
            for (DateTime mes = new DateTime(desde.Year, desde.Month, 1); mes <= ultimoDia; mes = mes.AddMonths(1))
            {
                DateTime m = mes;
                List<CompraMesFichaClub> delMes = compras.Where(c => c.Anio == m.Year && c.Mes == m.Month).ToList();
                dto.Meses.Add(new MesComprasClubDTO
                {
                    Anio = m.Year,
                    Mes = m.Month,
                    Compras = delMes.Sum(c => c.Compras),
                    Aparatos = delMes.Sum(c => c.Aparatos),
                    Parcial = (m.Year == desde.Year && m.Month == desde.Month && desde.Day != 1)
                        || (m.Year == ultimoDia.Year && m.Month == ultimoDia.Month && ultimoDia.Day != DateTime.DaysInMonth(m.Year, m.Month))
                });
            }
            foreach (string ficha in fichas ?? new List<string>())
            {
                List<CompraMesFichaClub> suyas = compras.Where(c => string.Equals(c.Cliente?.Trim(), ficha, StringComparison.OrdinalIgnoreCase)).ToList();
                dto.Fichas.Add(new FichaComprasClubDTO
                {
                    Cliente = ficha,
                    EsTitular = string.Equals(ficha, titular, StringComparison.OrdinalIgnoreCase),
                    Compras = suyas.Sum(c => c.Compras),
                    Aparatos = suyas.Sum(c => c.Aparatos),
                    Impagados = impagados.Count(i => string.Equals(i.Cliente?.Trim(), ficha, StringComparison.OrdinalIgnoreCase))
                });
            }
            return dto;
        }
    }

    /// <summary>Aprobar o rechazar varias propuestas en una llamada: la validación de la petición y el texto del resultado. Pura.</summary>
    public static class ReglaLoteClub
    {
        public const string APROBAR = "Aprobar";
        public const string RECHAZAR = "Rechazar";

        /// <summary>Null si se puede seguir; si no, el 400 (de usted).</summary>
        public static string Validar(PeticionLoteClubDTO peticion, bool aprobar)
        {
            List<int> ids = peticion?.Ids ?? new List<int>();
            if (!ids.Any())
            {
                return "Indique las propuestas (Ids).";
            }
            if (ids.Distinct().Count() > ResultadoLoteClubDTO.MAXIMO_IDS)
            {
                return $"Como mucho {ResultadoLoteClubDTO.MAXIMO_IDS} propuestas por llamada (ha mandado {ids.Distinct().Count()}).";
            }
            if (ids.Any(id => id <= 0))
            {
                return "Hay identificadores de propuesta que no son válidos.";
            }
            if (!aprobar && string.IsNullOrWhiteSpace(peticion.Motivo))
            {
                return "Para rechazar propuestas escriba el motivo.";
            }
            return null;
        }

        public static string Texto(ResultadoLoteClubDTO r)
        {
            string verbo = r.Accion == APROBAR ? "aprobar" : "rechazar";
            string participio = r.Accion == APROBAR ? "aprobado" : "rechazado";
            if (r.Ensayo)
            {
                return $"Ensayo: no se ha guardado nada. Se podrían {verbo} {r.Correctas} de {r.Total} propuestas" +
                    (r.Fallidas > 0 ? $"; {r.Fallidas} no (vea el motivo de cada una)." : ".");
            }
            return $"Se han {participio} {r.Correctas} de {r.Total} propuestas" +
                (r.Fallidas > 0 ? $"; {r.Fallidas} no se han podido {verbo} (vea el motivo de cada una)." : ".");
        }
    }

    /// <summary>
    /// GET api/Club/Miembros/Excel (14/12/26): el mismo listado que GET api/Club/Miembros (mismos filtros y permisos) en .xlsx con ClosedXML,
    /// como los demás …/Excel de la API (GeneradorExcelPendientesEntregar). Hoja «Miembros» y hoja «Resumen».
    /// </summary>
    public class GeneradorExcelMiembrosClub
    {
        public const string CONTENT_TYPE = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

        internal static readonly string[] COLUMNAS = { "Cliente", "Fichas", "Nombre", "Población", "Vendedor", "Nombre vendedor", "Aprueba",
            "Nivel", "Desde", "Aprobado por", "Excepción", "Motivo excepción", "Compras 12 meses", "Mínimo", "% del mínimo", "Falta",
            "% que falta", "Umbral de salida", "Zona de aviso", "Bajo el umbral", "Impagados", "Sin liquidar", "Días impagado", "Suspendida",
            "Siguiente nivel", "Falta para subir", "Sin foto" };

        public ByteArrayContent GenerarExcel(ListadoMiembrosClubDTO listado, DateTime hoy)
        {
            var contenido = new ByteArrayContent(GenerarBytes(listado));
            contenido.Headers.ContentType = new MediaTypeHeaderValue(CONTENT_TYPE);
            contenido.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = $"ClubOroPlatino_Miembros_{hoy:yyyyMMdd}.xlsx"
            };
            return contenido;
        }

        public byte[] GenerarBytes(ListadoMiembrosClubDTO listado)
        {
            listado = listado ?? new ListadoMiembrosClubDTO();
            using (var libro = new XLWorkbook())
            {
                IXLWorksheet ws = libro.Worksheets.Add("Miembros");
                for (int i = 0; i < COLUMNAS.Length; i++)
                {
                    ws.Cell(1, i + 1).Value = COLUMNAS[i];
                }
                IXLRange cabecera = ws.Range(1, 1, 1, COLUMNAS.Length);
                cabecera.Style.Font.Bold = true;
                cabecera.Style.Fill.BackgroundColor = XLColor.LightGray;
                int fila = 2;
                foreach (MiembroClubDTO m in listado.Miembros ?? new List<MiembroClubDTO>())
                {
                    int c = 1;
                    ws.Cell(fila, c++).Value = m.Cliente ?? string.Empty;
                    ws.Cell(fila, c++).Value = string.Join(", ", m.Fichas ?? new List<string>());
                    ws.Cell(fila, c++).Value = m.Nombre ?? string.Empty;
                    ws.Cell(fila, c++).Value = m.Poblacion ?? string.Empty;
                    ws.Cell(fila, c++).Value = m.Vendedor ?? string.Empty;
                    ws.Cell(fila, c++).Value = m.NombreVendedor ?? string.Empty;
                    ws.Cell(fila, c++).Value = m.Aprobador == AprobadoresClub.TELEFONO ? "Teléfono" : m.Aprobador ?? string.Empty;
                    ws.Cell(fila, c++).Value = m.Nivel ?? string.Empty;
                    Fecha(ws.Cell(fila, c++), m.Desde);
                    ws.Cell(fila, c++).Value = m.AprobadoPor ?? string.Empty;
                    ws.Cell(fila, c++).Value = SiNo(m.Excepcion);
                    ws.Cell(fila, c++).Value = m.MotivoExcepcion ?? string.Empty;
                    Euros(ws.Cell(fila, c++), m.Compras12Meses);
                    Euros(ws.Cell(fila, c++), m.Minimo);
                    Numero(ws.Cell(fila, c++), m.Porcentaje);
                    Euros(ws.Cell(fila, c++), m.Falta);
                    Numero(ws.Cell(fila, c++), m.PorcentajeFalta);
                    Euros(ws.Cell(fila, c++), m.UmbralSalida);
                    ws.Cell(fila, c++).Value = SiNo(m.ZonaAviso);
                    ws.Cell(fila, c++).Value = SiNo(m.BajoUmbralSalida);
                    ws.Cell(fila, c++).Value = m.Impagados;
                    ws.Cell(fila, c++).Value = m.ImpagadosSinLiquidar;
                    if (m.DiasImpagado.HasValue)
                    {
                        ws.Cell(fila, c).Value = m.DiasImpagado.Value;
                    }
                    c++;
                    ws.Cell(fila, c++).Value = SiNo(m.Suspendido);
                    ws.Cell(fila, c++).Value = m.SiguienteNivel ?? string.Empty;
                    if (m.FaltaParaSubir.HasValue)
                    {
                        Euros(ws.Cell(fila, c), m.FaltaParaSubir.Value);
                    }
                    c++;
                    ws.Cell(fila, c).Value = SiNo(m.SinFoto);
                    fila++;
                }
                ws.SheetView.FreezeRows(1);
                ws.Columns(1, COLUMNAS.Length).AdjustToContents();

                IXLWorksheet resumen = libro.Worksheets.Add("Resumen");
                int r = 1;
                Par(resumen, r++, "Empresa", listado.Empresa);
                Par(resumen, r++, "En vigor", SiNo(listado.Vigente));
                Par(resumen, r++, "Entra en vigor el", listado.VigenteDesde == default ? null : listado.VigenteDesde.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
                Par(resumen, r++, "Por qué no está en vigor", listado.MotivoNoVigente);
                Par(resumen, r++, "Cálculo (foto) del", listado.FotoFecha?.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));
                Par(resumen, r++, "Miembros en la hoja", (listado.Miembros?.Count ?? 0).ToString(CultureInfo.InvariantCulture));
                Par(resumen, r++, "Platino (todo el club)", $"{listado.Platino} ({listado.ExcepcionesPlatino} excepciones)");
                Par(resumen, r++, "Oro (todo el club)", $"{listado.Oro} ({listado.ExcepcionesOro} excepciones)");
                Par(resumen, r++, "Mínimo Platino", TextosClub.Euros(listado.MinimoPlatino));
                Par(resumen, r++, "Mínimo Oro", TextosClub.Euros(listado.MinimoOro));
                Par(resumen, r, "Aviso", listado.Aviso);
                resumen.Column(1).Style.Font.Bold = true;
                resumen.Columns(1, 2).AdjustToContents();

                using (var ms = new MemoryStream())
                {
                    libro.SaveAs(ms);
                    return ms.ToArray();
                }
            }
        }

        private static string SiNo(bool valor) => valor ? "Sí" : "No";

        private static void Fecha(IXLCell celda, DateTime fecha)
        {
            if (fecha != default)
            {
                celda.Value = fecha;
                celda.Style.NumberFormat.Format = "dd/mm/yyyy";
            }
        }

        private static void Euros(IXLCell celda, decimal importe)
        {
            celda.Value = importe;
            celda.Style.NumberFormat.Format = "#,##0.00 €";
        }

        private static void Numero(IXLCell celda, decimal? valor)
        {
            if (valor.HasValue)
            {
                celda.Value = valor.Value;
                celda.Style.NumberFormat.Format = "0.0";
            }
        }

        private static void Par(IXLWorksheet ws, int fila, string clave, string valor)
        {
            ws.Cell(fila, 1).Value = clave;
            ws.Cell(fila, 2).Value = valor ?? string.Empty;
        }
    }
}
