using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta.Autorizaciones
{
    /// <summary>
    /// Incidencia 1556 (02/12/26): la solicitud autorizada de la que una Pendiente parece la misma petición (en el listado, en el detalle
    /// y en el 409 AUTORIZACION_POSIBLE_DUPLICADA de Autorizar).
    /// </summary>
    public class PosibleDuplicadaDTO
    {
        public int Id { get; set; }
        public DateTime FechaSolicitud { get; set; }
        /// <summary>El pedido que ya se creó al autorizarla.</summary>
        public int PedidoCreado { get; set; }
        /// <summary>Base imponible de aquel borrador.</summary>
        public decimal Importe { get; set; }
    }

    /// <summary>Lo que la regla necesita de una solicitud: quién, cuándo, cómo está y sus líneas de producto (producto → cantidad).</summary>
    public class SolicitudComparable
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Solicitante { get; set; }
        public DateTime FechaSolicitud { get; set; }
        public string Estado { get; set; }
        public int? PedidoCreado { get; set; }
        public decimal Importe { get; set; }
        /// <summary>Producto (sin espacios, en mayúsculas) → cantidad total. Vacío si el pedido no se lee.</summary>
        public Dictionary<string, int> Lineas { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Con las líneas sacadas del JSON guardado (si no se lee, sin líneas: no casará con nada).</summary>
        public static SolicitudComparable De(FilaAutorizacionPedido f) => f == null ? null : new SolicitudComparable
        {
            Id = f.Id,
            Empresa = f.Empresa,
            Cliente = f.Cliente,
            Contacto = f.Contacto,
            Solicitante = f.Solicitante,
            FechaSolicitud = f.FechaSolicitud,
            Estado = f.Estado,
            PedidoCreado = f.PedidoCreado,
            Importe = f.Importe,
            Lineas = ReglaAutorizacionDuplicada.LineasDeJson(f.PedidoJson)
        };
    }

    /// <summary>
    /// Incidencia 1556 (Carlos 02/12/26). Caso: un vendedor pidió autorización a las 12:49 (petición 9, 256,28 €, 17 líneas) y a las 12:51
    /// la volvió a pedir con dos descuentos cambiados (petición 10, 253,41 €, las mismas 17 referencias y cantidades). Se autorizó la 10 y
    /// la 9 se quedó pendiente; como las pendientes ya no caducan (Nesto#657), volvió a salir cinco días después y, si se hubiera podido
    /// autorizar, el pedido habría salido dos veces.
    /// LA REGLA (pura): una Pendiente es «posible duplicada» de otra solicitud del MISMO cliente, contacto y solicitante, pedida en
    /// <see cref="VENTANA"/> antes o después, que ya está AUTORIZADA con su pedido creado, y cuyas líneas de producto coinciden en producto
    /// y cantidad en al menos <see cref="COINCIDENCIA_MINIMA"/> (los precios y los descuentos no cuentan: es justo lo que se cambia al
    /// reintentar). Si hay varias, la más cercana en el tiempo.
    /// </summary>
    public static class ReglaAutorizacionDuplicada
    {
        /// <summary>24 horas antes o después.</summary>
        public static readonly TimeSpan VENTANA = TimeSpan.FromHours(24);
        /// <summary>80 % de los productos (los de las dos peticiones, el que más tenga) con la misma cantidad.</summary>
        public const decimal COINCIDENCIA_MINIMA = 0.80m;
        public const string CODIGO = "AUTORIZACION_POSIBLE_DUPLICADA";

        private static readonly CultureInfo castellano = new CultureInfo("es-ES");

        /// <summary>Las líneas de producto (tipo 1) agrupadas por producto, con la cantidad sumada.</summary>
        public static Dictionary<string, int> LineasDe(PedidoVentaDTO pedido)
        {
            var lineas = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (LineaPedidoVentaDTO l in pedido?.Lineas ?? new List<LineaPedidoVentaDTO>())
            {
                string producto = l?.Producto?.Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(producto) || (l.tipoLinea ?? Constantes.TiposLineaVenta.PRODUCTO) != Constantes.TiposLineaVenta.PRODUCTO)
                {
                    continue;
                }
                lineas[producto] = (lineas.TryGetValue(producto, out int c) ? c : 0) + l.Cantidad;
            }
            return lineas;
        }

        /// <summary>Las de <see cref="LineasDe"/> desde el JSON guardado; vacío si no se lee. Nunca lanza.</summary>
        public static Dictionary<string, int> LineasDeJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            }
            try
            {
                return LineasDe(JsonConvert.DeserializeObject<PedidoVentaDTO>(json));
            }
            catch (Exception)
            {
                return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Los productos con la MISMA cantidad en las dos, entre los productos distintos de la que más tenga (0 si alguna no tiene
        /// líneas de producto).
        /// </summary>
        public static decimal Coincidencia(IReadOnlyDictionary<string, int> a, IReadOnlyDictionary<string, int> b)
        {
            if (a == null || b == null || a.Count == 0 || b.Count == 0)
            {
                return 0;
            }
            int iguales = a.Count(kv => b.TryGetValue(kv.Key, out int cantidad) && cantidad == kv.Value);
            return (decimal)iguales / Math.Max(a.Count, b.Count);
        }

        /// <summary>
        /// La autorizada de la que <paramref name="pendiente"/> parece la misma petición, o null. Solo para una Pendiente; la candidata
        /// tiene que estar Autorizada con su pedido creado.
        /// </summary>
        public static SolicitudComparable DuplicadaDe(SolicitudComparable pendiente, IEnumerable<SolicitudComparable> otras)
        {
            if (pendiente == null || pendiente.Estado != EstadosAutorizacionPedido.PENDIENTE)
            {
                return null;
            }
            return (otras ?? Enumerable.Empty<SolicitudComparable>())
                .Where(o => o != null && o.Id != pendiente.Id)
                .Where(o => o.Estado == EstadosAutorizacionPedido.AUTORIZADA && o.PedidoCreado.HasValue && o.PedidoCreado.Value > 0)
                .Where(o => Igual(o.Empresa, pendiente.Empresa) && Igual(o.Cliente, pendiente.Cliente) && Igual(Contacto(o.Contacto), Contacto(pendiente.Contacto)))
                .Where(o => ReglasAutorizacionPedido.EsDe(o.Solicitante, pendiente.Solicitante))
                .Where(o => Distancia(o, pendiente) <= VENTANA)
                .Where(o => Coincidencia(pendiente.Lineas, o.Lineas) >= COINCIDENCIA_MINIMA)
                .OrderBy(o => Distancia(o, pendiente))
                .ThenByDescending(o => o.Id)
                .FirstOrDefault();
        }

        /// <summary>Para cada Pendiente de <paramref name="solicitudes"/>, su posible duplicada (Id de la pendiente → la autorizada).</summary>
        public static Dictionary<int, SolicitudComparable> Duplicadas(IEnumerable<SolicitudComparable> solicitudes)
        {
            List<SolicitudComparable> todas = (solicitudes ?? Enumerable.Empty<SolicitudComparable>()).Where(s => s != null)
                .GroupBy(s => s.Id).Select(g => g.First()).ToList();
            var resultado = new Dictionary<int, SolicitudComparable>();
            foreach (SolicitudComparable pendiente in todas.Where(s => s.Estado == EstadosAutorizacionPedido.PENDIENTE))
            {
                SolicitudComparable duplicada = DuplicadaDe(pendiente, todas);
                if (duplicada != null)
                {
                    resultado[pendiente.Id] = duplicada;
                }
            }
            return resultado;
        }

        public static PosibleDuplicadaDTO ADto(SolicitudComparable autorizada) => autorizada == null ? null : new PosibleDuplicadaDTO
        {
            Id = autorizada.Id,
            FechaSolicitud = autorizada.FechaSolicitud,
            PedidoCreado = autorizada.PedidoCreado ?? 0,
            Importe = autorizada.Importe
        };

        /// <summary>
        /// «Parece la misma petición que la de las 12:51, que ya se autorizó y es el pedido 931878. Si la autoriza, saldrá el pedido dos
        /// veces.» Si no es del mismo día que la pendiente: «… que la del 01/12 a las 12:51, …».
        /// </summary>
        public static string Texto(DateTime fechaPendiente, PosibleDuplicadaDTO autorizada)
        {
            if (autorizada == null)
            {
                return null;
            }
            string hora = autorizada.FechaSolicitud.ToString("HH:mm", castellano);
            string cual = autorizada.FechaSolicitud.Date == fechaPendiente.Date
                ? $"la de las {hora}"
                : $"la del {autorizada.FechaSolicitud.ToString("dd/MM", castellano)} a las {hora}";
            return $"Parece la misma petición que {cual}, que ya se autorizó y es el pedido {autorizada.PedidoCreado}. " +
                "Si la autoriza, saldrá el pedido dos veces.";
        }

        private static TimeSpan Distancia(SolicitudComparable a, SolicitudComparable b) => (a.FechaSolicitud - b.FechaSolicitud).Duration();

        private static string Contacto(string contacto) => string.IsNullOrWhiteSpace(contacto) ? "0" : contacto.Trim();

        private static bool Igual(string a, string b) => string.Equals(a?.Trim() ?? string.Empty, b?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }
}
