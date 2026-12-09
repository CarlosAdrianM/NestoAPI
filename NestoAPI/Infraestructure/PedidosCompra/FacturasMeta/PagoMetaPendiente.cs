using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra.FacturasMeta
{
    /// <summary>
    /// GET api/Bancos/PagoMetaPendiente (Carlos 09/12/26): dado un cargo de PayPal (importe y fecha), la factura de Meta PENDIENTE de pago en
    /// el extracto del proveedor de ese importe exacto y con fecha a ±<see cref="ReglaPagoMetaPendiente.DIAS"/> días, para que la regla del
    /// cuadre de banco de Nesto la pague. Solo lectura.
    /// </summary>
    public class PagoMetaPendienteDTO
    {
        public string Empresa { get; set; }
        public string Proveedor { get; set; }
        public decimal Importe { get; set; }
        public DateTime Fecha { get; set; }
        public bool Encontrada { get; set; }
        /// <summary>Varias igual de cercanas: no se elige ninguna (en <see cref="Candidatas"/> van todas).</summary>
        public bool Dudoso { get; set; }
        /// <summary>La que se pagaría (null si no hay o es dudoso).</summary>
        public FacturaMetaPendienteDTO Factura { get; set; }
        /// <summary>Las de ese importe en la ventana, de la más cercana a la más lejana.</summary>
        public List<FacturaMetaPendienteDTO> Candidatas { get; set; } = new List<FacturaMetaPendienteDTO>();
        public string Mensaje { get; set; }
    }

    /// <summary>Una cartera pendiente del proveedor (ExtractoProveedor, TipoApunte 2).</summary>
    public class FacturaMetaPendienteDTO
    {
        /// <summary>ExtractoProveedor.[NºOrden]: lo que se liquida al pagar (como PagoPendienteUnico).</summary>
        public int NumeroOrden { get; set; }
        public string Contacto { get; set; }
        public DateTime Fecha { get; set; }
        /// <summary>Nuestro número de factura (NºDocumento).</summary>
        public string Documento { get; set; }
        /// <summary>El número de Meta (NºDocumentoProv; FBADS-…).</summary>
        public string DocumentoProveedor { get; set; }
        public decimal ImportePendiente { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        /// <summary>Días entre la factura y el cargo (valor absoluto).</summary>
        public int Dias { get; set; }
    }

    /// <summary>Pura: la más cercana en fecha; si hay varias igual de cercanas, todas y «dudoso».</summary>
    public static class ReglaPagoMetaPendiente
    {
        public const int DIAS = 5;

        public static PagoMetaPendienteDTO Decidir(string empresa, string proveedor, decimal importe, DateTime fecha, IEnumerable<FacturaMetaPendienteDTO> pendientes)
        {
            decimal buscado = Math.Abs(importe);
            var r = new PagoMetaPendienteDTO { Empresa = empresa, Proveedor = proveedor, Importe = importe, Fecha = fecha.Date };
            r.Candidatas = (pendientes ?? Enumerable.Empty<FacturaMetaPendienteDTO>())
                .Where(p => Math.Abs(p.ImportePendiente) == buscado && Math.Abs((p.Fecha.Date - fecha.Date).TotalDays) <= DIAS)
                .Select(p => { p.Dias = (int)Math.Abs((p.Fecha.Date - fecha.Date).TotalDays); return p; })
                .OrderBy(p => p.Dias).ThenBy(p => p.Fecha).ThenBy(p => p.NumeroOrden)
                .ToList();
            if (r.Candidatas.Count == 0)
            {
                r.Mensaje = $"No hay ninguna factura del proveedor {proveedor} pendiente de {buscado:0.00} € entre el {fecha.AddDays(-DIAS):dd/MM/yyyy} y el {fecha.AddDays(DIAS):dd/MM/yyyy}.";
                return r;
            }
            int menor = r.Candidatas[0].Dias;
            List<FacturaMetaPendienteDTO> masCercanas = r.Candidatas.Where(c => c.Dias == menor).ToList();
            if (masCercanas.Count > 1)
            {
                r.Dudoso = true;
                r.Mensaje = $"Hay {masCercanas.Count} facturas pendientes de {buscado:0.00} € igual de cercanas ({string.Join(", ", masCercanas.Select(c => c.DocumentoProveedor ?? c.Documento))}): elíjala a mano.";
                return r;
            }
            r.Encontrada = true;
            r.Factura = masCercanas[0];
            r.Mensaje = $"Factura {r.Factura.DocumentoProveedor ?? r.Factura.Documento} del {r.Factura.Fecha:dd/MM/yyyy}, nº orden {r.Factura.NumeroOrden}.";
            return r;
        }
    }

    public interface ILectorPagoMetaPendiente
    {
        Task<List<FacturaMetaPendienteDTO>> Leer(string empresa, string proveedor, decimal importe, DateTime desde, DateTime hasta);
    }

    /// <summary>Una consulta: la cartera pendiente del proveedor de ese importe (con cualquier signo) en la ventana de fechas.</summary>
    public class LectorPagoMetaPendienteSql : ILectorPagoMetaPendiente
    {
        public async Task<List<FacturaMetaPendienteDTO>> Leer(string empresa, string proveedor, decimal importe, DateTime desde, DateTime hasta)
        {
            using (var db = new NVEntities())
            {
                return await Leer(db, empresa, proveedor, importe, desde, hasta).ConfigureAwait(false);
            }
        }

        internal static async Task<List<FacturaMetaPendienteDTO>> Leer(NVEntities db, string empresa, string proveedor, decimal importe, DateTime desde, DateTime hasta)
        {
            decimal positivo = Math.Abs(importe);
            decimal negativo = -positivo;
            DateTime inicio = desde.Date;
            DateTime fin = hasta.Date.AddDays(1);
            return await db.ExtractosProveedor.AsNoTracking()
                .Where(e => e.Empresa == empresa && e.Número == proveedor && e.TipoApunte == Constantes.TiposExtractoCliente.CARTERA
                    && (e.ImportePdte == negativo || e.ImportePdte == positivo) && e.Fecha >= inicio && e.Fecha < fin)
                .Select(e => new FacturaMetaPendienteDTO
                {
                    NumeroOrden = e.NºOrden,
                    Contacto = e.Contacto.Trim(),
                    Fecha = e.Fecha,
                    Documento = e.NºDocumento.Trim(),
                    DocumentoProveedor = e.NºDocumentoProv.Trim(),
                    ImportePendiente = e.ImportePdte,
                    Delegacion = e.Delegación.Trim(),
                    FormaVenta = e.FormaVenta.Trim()
                })
                .ToListAsync().ConfigureAwait(false);
        }
    }

    public class ServicioPagoMetaPendiente
    {
        private readonly ILectorPagoMetaPendiente lector;
        private readonly Func<ParametrosFacturasMeta> parametros;

        public ServicioPagoMetaPendiente(ILectorPagoMetaPendiente lector, Func<ParametrosFacturasMeta> parametros)
        {
            this.lector = lector;
            this.parametros = parametros;
        }

        public async Task<PagoMetaPendienteDTO> Buscar(string empresa, decimal importe, DateTime fecha)
        {
            string proveedor = (parametros?.Invoke() ?? new ParametrosFacturasMeta()).Proveedor;
            List<FacturaMetaPendienteDTO> filas = await lector.Leer(empresa, proveedor, importe,
                fecha.Date.AddDays(-ReglaPagoMetaPendiente.DIAS), fecha.Date.AddDays(ReglaPagoMetaPendiente.DIAS)).ConfigureAwait(false);
            return ReglaPagoMetaPendiente.Decidir(empresa, proveedor, importe, fecha, filas);
        }
    }
}
