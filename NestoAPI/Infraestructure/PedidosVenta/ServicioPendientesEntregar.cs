using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>Una línea de pedido de venta pendiente de entregar (Nesto#552).</summary>
    public class LineaPendienteEntregarDTO
    {
        public int Pedido { get; set; }
        public int Linea { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string NombreCliente { get; set; }
        public string Vendedor { get; set; }
        public string Almacen { get; set; }
        public DateTime FechaEntrega { get; set; }
        public string Producto { get; set; }
        public string Texto { get; set; }
        public short Cantidad { get; set; }
        public decimal Bruto { get; set; }
        public string Usuario { get; set; }
        // Sugerencia 1627 (10/12/26): aditivos, de la misma consulta
        /// <summary>Teléfono de la ficha del cliente (el contacto de la línea), tal cual está en la ficha.</summary>
        public string Telefono { get; set; }
        /// <summary>Fecha del pedido (cabecera).</summary>
        public DateTime? FechaPedido { get; set; }
        /// <summary>El pedido es una nota de entrega.</summary>
        public bool NotaEntrega { get; set; }
        /// <summary>«NE928000» si es una nota de entrega (como se pinta y se lee en el código de barras); null si no.</summary>
        public string NumeroNota { get; set; }
    }

    /// <summary>
    /// Sugerencia 1627 (10/12/26): «Una fila por pedido» de «Pendientes de entregar». Se agrupa en memoria a partir de las mismas
    /// líneas (la misma consulta, sin otra ida a la base de datos).
    /// </summary>
    public class PedidoPendienteEntregarDTO
    {
        public int Pedido { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string NombreCliente { get; set; }
        public string Telefono { get; set; }
        public string Vendedor { get; set; }
        /// <summary>Almacenes de sus líneas pendientes, distintos y ordenados, separados por «, ».</summary>
        public string Almacen { get; set; }
        public DateTime? FechaPedido { get; set; }
        /// <summary>La primera fecha de entrega de sus líneas pendientes.</summary>
        public DateTime FechaEntrega { get; set; }
        public bool NotaEntrega { get; set; }
        public string NumeroNota { get; set; }
        public int NumeroLineas { get; set; }
        /// <summary>Suma de las cantidades pendientes.</summary>
        public int Unidades { get; set; }
        public decimal Bruto { get; set; }
    }

    /// <summary>
    /// Nesto#552 (sugerencia 717, Manuel): todas las líneas de producto pendientes de entregar (sin albarán, estado
    /// -1 o 1; sin presupuestos) de todos los almacenes. Solo lectura y en una única consulta (se usa en horario); al proyectar a un tipo anónimo EF no rastrea las entidades.
    /// </summary>
    public class ServicioPendientesEntregar
    {
        private readonly NVEntities db;

        public ServicioPendientesEntregar(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public async Task<List<LineaPendienteEntregarDTO>> Listar(string empresa, string almacen = null, string producto = null, string vendedor = null)
        {
            string empresaFiltro = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            string almacenFiltro = string.IsNullOrWhiteSpace(almacen) ? null : almacen.Trim();
            string productoFiltro = string.IsNullOrWhiteSpace(producto) ? null : producto.Trim();
            string vendedorFiltro = string.IsNullOrWhiteSpace(vendedor) ? null : vendedor.Trim();
            const short PENDIENTE = Constantes.EstadosLineaVenta.PENDIENTE;
            const short EN_CURSO = Constantes.EstadosLineaVenta.EN_CURSO;
            const byte TIPO_PRODUCTO = Constantes.TiposLineaVenta.PRODUCTO;

            IQueryable<LinPedidoVta> lineas = db.LinPedidoVtas
                .Where(l => l.Empresa == empresaFiltro
                    && (l.Estado == PENDIENTE || l.Estado == EN_CURSO)
                    && l.TipoLinea == TIPO_PRODUCTO);
            if (almacenFiltro != null)
            {
                lineas = lineas.Where(l => l.Almacén == almacenFiltro);
            }
            if (productoFiltro != null)
            {
                lineas = lineas.Where(l => l.Producto == productoFiltro);
            }

            var consulta = from l in lineas
                           join c in db.CabPedidoVtas on new { l.Empresa, l.Número } equals new { c.Empresa, c.Número }
                           join cl in db.Clientes on new { l.Empresa, l.Nº_Cliente, l.Contacto } equals new { cl.Empresa, cl.Nº_Cliente, cl.Contacto } into clientes
                           from cl in clientes.DefaultIfEmpty()
                           select new
                           {
                               l.Número,
                               l.Nº_Orden,
                               l.Nº_Cliente,
                               l.Contacto,
                               Nombre = cl == null ? null : cl.Nombre,
                               c.Vendedor,
                               l.Almacén,
                               l.Fecha_Entrega,
                               l.Producto,
                               l.Texto,
                               l.Cantidad,
                               l.Bruto,
                               l.Usuario,
                               Telefono = cl == null ? null : cl.Teléfono,
                               FechaPedido = c.Fecha,
                               c.NotaEntrega
                           };
            if (vendedorFiltro != null)
            {
                consulta = consulta.Where(x => x.Vendedor == vendedorFiltro);
            }

            var filas = await consulta.ToListAsync().ConfigureAwait(false);
            return filas
                .Select(x => new LineaPendienteEntregarDTO
                {
                    Pedido = x.Número,
                    Linea = x.Nº_Orden,
                    Cliente = x.Nº_Cliente?.Trim(),
                    Contacto = x.Contacto?.Trim(),
                    NombreCliente = x.Nombre?.Trim(),
                    Vendedor = x.Vendedor?.Trim(),
                    Almacen = x.Almacén?.Trim(),
                    FechaEntrega = x.Fecha_Entrega,
                    Producto = x.Producto?.Trim(),
                    Texto = x.Texto?.Trim(),
                    Cantidad = x.Cantidad ?? 0,
                    Bruto = x.Bruto,
                    Usuario = x.Usuario?.Trim(),
                    Telefono = string.IsNullOrWhiteSpace(x.Telefono) ? null : x.Telefono.Trim(),
                    FechaPedido = x.FechaPedido,
                    NotaEntrega = x.NotaEntrega,
                    NumeroNota = x.NotaEntrega ? Agencias.RepartoPropio.CodigoNotaEntrega.Documento(false, x.Número) : null
                })
                .OrderBy(x => x.FechaEntrega)
                .ThenBy(x => x.Pedido)
                .ThenBy(x => x.Linea)
                .ToList();
        }

        /// <summary>Sugerencia 1627: las mismas líneas de <see cref="Listar"/>, una fila por pedido.</summary>
        public async Task<List<PedidoPendienteEntregarDTO>> ListarPorPedido(string empresa, string almacen = null, string producto = null, string vendedor = null)
        {
            return AgruparPorPedido(await Listar(empresa, almacen, producto, vendedor).ConfigureAwait(false));
        }

        /// <summary>
        /// Sugerencia 1627: agrupa por pedido. Cliente, contacto, nombre y teléfono, los de su primera línea (un pedido es de un cliente;
        /// si alguna línea fuera de otro contacto manda la primera). Mismo orden que las líneas: por la primera fecha de entrega y el pedido.
        /// </summary>
        public static List<PedidoPendienteEntregarDTO> AgruparPorPedido(IEnumerable<LineaPendienteEntregarDTO> lineas)
        {
            return (lineas ?? Enumerable.Empty<LineaPendienteEntregarDTO>())
                .GroupBy(l => l.Pedido)
                .Select(g =>
                {
                    LineaPendienteEntregarDTO primera = g.OrderBy(l => l.Linea).First();
                    return new PedidoPendienteEntregarDTO
                    {
                        Pedido = g.Key,
                        Cliente = primera.Cliente,
                        Contacto = primera.Contacto,
                        NombreCliente = primera.NombreCliente,
                        Telefono = primera.Telefono,
                        Vendedor = primera.Vendedor,
                        Almacen = string.Join(", ", g.Select(l => l.Almacen).Where(a => !string.IsNullOrWhiteSpace(a)).Distinct().OrderBy(a => a)),
                        FechaPedido = primera.FechaPedido,
                        FechaEntrega = g.Min(l => l.FechaEntrega),
                        NotaEntrega = primera.NotaEntrega,
                        NumeroNota = primera.NumeroNota,
                        NumeroLineas = g.Count(),
                        Unidades = g.Sum(l => (int)l.Cantidad),
                        Bruto = g.Sum(l => l.Bruto)
                    };
                })
                .OrderBy(p => p.FechaEntrega)
                .ThenBy(p => p.Pedido)
                .ToList();
        }
    }
}
