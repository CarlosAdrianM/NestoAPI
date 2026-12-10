using ClosedXML.Excel;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Nesto#552: el Excel (.xlsx, ClosedXML) de las líneas pendientes de entregar. Mismas filas que el JSON de
    /// GET api/PedidosVenta/PendientesEntregar, con el total de bruto al pie.
    /// </summary>
    public class GeneradorExcelPendientesEntregar
    {
        public const string CONTENT_TYPE = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
        internal static readonly string[] COLUMNAS = { "Pedido", "Cliente", "Contacto", "Nombre", "Vendedor", "Almacén",
            "Fecha entrega", "Producto", "Descripción", "Cantidad", "Bruto", "Usuario",
            // Sugerencia 1627: al final
            "Teléfono", "Fecha pedido", "Nota de entrega" };
        /// <summary>Sugerencia 1627: «Una fila por pedido».</summary>
        internal static readonly string[] COLUMNAS_POR_PEDIDO = { "Pedido", "Cliente", "Contacto", "Nombre", "Teléfono", "Fecha pedido",
            "Nota de entrega", "Vendedor", "Almacén", "Primera entrega", "Líneas", "Unidades", "Bruto" };

        public ByteArrayContent GenerarExcel(List<LineaPendienteEntregarDTO> lineas, DateTime hoy)
        {
            ByteArrayContent contenido = new ByteArrayContent(GenerarBytes(lineas));
            contenido.Headers.ContentType = new MediaTypeHeaderValue(CONTENT_TYPE);
            contenido.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = $"PendientesEntregar_{hoy:yyyyMMdd}.xlsx"
            };
            return contenido;
        }

        /// <summary>Sugerencia 1627: el Excel de «Una fila por pedido».</summary>
        public ByteArrayContent GenerarExcelPorPedido(List<PedidoPendienteEntregarDTO> pedidos, DateTime hoy)
        {
            ByteArrayContent contenido = new ByteArrayContent(GenerarBytesPorPedido(pedidos));
            contenido.Headers.ContentType = new MediaTypeHeaderValue(CONTENT_TYPE);
            contenido.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = $"PendientesEntregarPorPedido_{hoy:yyyyMMdd}.xlsx"
            };
            return contenido;
        }

        private static IXLWorksheet Hoja(XLWorkbook libro, string[] columnas)
        {
            IXLWorksheet ws = libro.Worksheets.Add("Pendientes de entregar");
            for (int i = 0; i < columnas.Length; i++)
            {
                ws.Cell(1, i + 1).Value = columnas[i];
            }
            IXLRange cabecera = ws.Range(1, 1, 1, columnas.Length);
            cabecera.Style.Font.Bold = true;
            cabecera.Style.Fill.BackgroundColor = XLColor.LightGray;
            return ws;
        }

        private static void Fecha(IXLCell celda, DateTime? fecha)
        {
            if (fecha.HasValue)
            {
                celda.Value = fecha.Value;
                celda.Style.NumberFormat.Format = "dd/mm/yyyy";
            }
        }

        private static byte[] Guardar(XLWorkbook libro)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                libro.SaveAs(ms);
                return ms.ToArray();
            }
        }

        public byte[] GenerarBytesPorPedido(List<PedidoPendienteEntregarDTO> pedidos)
        {
            pedidos = pedidos ?? new List<PedidoPendienteEntregarDTO>();
            using (XLWorkbook libro = new XLWorkbook())
            {
                IXLWorksheet ws = Hoja(libro, COLUMNAS_POR_PEDIDO);
                int fila = 2;
                int totalLineas = 0;
                int totalUnidades = 0;
                decimal totalBruto = 0;
                foreach (PedidoPendienteEntregarDTO p in pedidos)
                {
                    ws.Cell(fila, 1).Value = p.Pedido;
                    ws.Cell(fila, 2).Value = p.Cliente;
                    ws.Cell(fila, 3).Value = p.Contacto;
                    ws.Cell(fila, 4).Value = p.NombreCliente;
                    ws.Cell(fila, 5).Value = p.Telefono;
                    Fecha(ws.Cell(fila, 6), p.FechaPedido);
                    ws.Cell(fila, 7).Value = p.NumeroNota;
                    ws.Cell(fila, 8).Value = p.Vendedor;
                    ws.Cell(fila, 9).Value = p.Almacen;
                    Fecha(ws.Cell(fila, 10), p.FechaEntrega);
                    ws.Cell(fila, 11).Value = p.NumeroLineas;
                    ws.Cell(fila, 12).Value = p.Unidades;
                    ws.Cell(fila, 13).Value = p.Bruto;
                    ws.Cell(fila, 13).Style.NumberFormat.Format = "#,##0.00 €";
                    totalLineas += p.NumeroLineas;
                    totalUnidades += p.Unidades;
                    totalBruto += p.Bruto;
                    fila++;
                }
                ws.Cell(fila, 10).Value = $"Total ({pedidos.Count} pedidos):";
                ws.Cell(fila, 11).Value = totalLineas;
                ws.Cell(fila, 12).Value = totalUnidades;
                ws.Cell(fila, 13).Value = totalBruto;
                ws.Cell(fila, 13).Style.NumberFormat.Format = "#,##0.00 €";
                ws.Range(fila, 10, fila, 13).Style.Font.Bold = true;
                ws.SheetView.FreezeRows(1);
                ws.Columns(1, COLUMNAS_POR_PEDIDO.Length).AdjustToContents();
                return Guardar(libro);
            }
        }

        public byte[] GenerarBytes(List<LineaPendienteEntregarDTO> lineas)
        {
            lineas = lineas ?? new List<LineaPendienteEntregarDTO>();
            using (XLWorkbook libro = new XLWorkbook())
            {
                IXLWorksheet ws = Hoja(libro, COLUMNAS);

                int fila = 2;
                decimal totalBruto = 0;
                foreach (LineaPendienteEntregarDTO l in lineas)
                {
                    ws.Cell(fila, 1).Value = l.Pedido;
                    ws.Cell(fila, 2).Value = l.Cliente;
                    ws.Cell(fila, 3).Value = l.Contacto;
                    ws.Cell(fila, 4).Value = l.NombreCliente;
                    ws.Cell(fila, 5).Value = l.Vendedor;
                    ws.Cell(fila, 6).Value = l.Almacen;
                    ws.Cell(fila, 7).Value = l.FechaEntrega;
                    ws.Cell(fila, 7).Style.NumberFormat.Format = "dd/mm/yyyy";
                    ws.Cell(fila, 8).Value = l.Producto;
                    ws.Cell(fila, 9).Value = l.Texto;
                    ws.Cell(fila, 10).Value = l.Cantidad;
                    ws.Cell(fila, 11).Value = l.Bruto;
                    ws.Cell(fila, 11).Style.NumberFormat.Format = "#,##0.00 €";
                    ws.Cell(fila, 12).Value = l.Usuario;
                    ws.Cell(fila, 13).Value = l.Telefono;
                    Fecha(ws.Cell(fila, 14), l.FechaPedido);
                    ws.Cell(fila, 15).Value = l.NumeroNota;
                    totalBruto += l.Bruto;
                    fila++;
                }
                ws.Cell(fila, 10).Value = $"Total ({lineas.Count} líneas):";
                ws.Cell(fila, 11).Value = totalBruto;
                ws.Cell(fila, 11).Style.NumberFormat.Format = "#,##0.00 €";
                ws.Range(fila, 10, fila, 11).Style.Font.Bold = true;
                ws.SheetView.FreezeRows(1);
                ws.Columns(1, COLUMNAS.Length).AdjustToContents();
                return Guardar(libro);
            }
        }
    }
}
