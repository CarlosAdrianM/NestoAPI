using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.Productos
{
    /// <summary>
    /// Sugerencia 1555 (Carlos, 02/12/26): la pestaña «Kit» de la ficha de producto de Nesto dice cuántas unidades DISPONIBLES hay de cada
    /// componente en cada almacén, para pintar las líneas como la plantilla de venta y decir cuántos kits se pueden montar. Las mismas
    /// cuentas que la ficha pinta arriba (Stock, Pendientes de Entregar, Pendientes de Reposición, Cantidad Disponible), pero de VARIOS
    /// productos en una sola ida a la BD.
    /// </summary>
    public class DisponibleProductoDTO
    {
        public string Producto { get; set; }
        /// <summary>El disponible de la empresa: <see cref="ProductoDTO.CalcularCantidadDisponibleTotal"/> sobre los almacenes de la lista.</summary>
        public int CantidadDisponibleTotal { get; set; }
        /// <summary>Uno por almacén pedido, en el orden pedido (con ceros si no hay nada).</summary>
        public List<DisponibleAlmacenDTO> Almacenes { get; set; } = new List<DisponibleAlmacenDTO>();
    }

    public class DisponibleAlmacenDTO
    {
        public string Almacen { get; set; }
        public int Stock { get; set; }
        public int PendienteEntregar { get; set; }
        public int PendienteReposicion { get; set; }
        /// <summary><see cref="ProductoDTO.StockProducto.CantidadDisponible"/>: Stock − PendienteEntregar + PendienteReposicion, nunca negativo.</summary>
        public int CantidadDisponible { get; set; }
    }

    /// <summary>Una fila de lo que se lee: las sumas de un producto en un almacén.</summary>
    public class CantidadesStockAlmacen
    {
        public string Producto { get; set; }
        public string Almacen { get; set; }
        public int Stock { get; set; }
        public int PendienteEntregar { get; set; }
        public int PendienteReposicion { get; set; }
    }

    /// <summary>
    /// LA REGLA (pura): monta la respuesta con las fórmulas que ya existen, sin repetirlas: el disponible de cada almacén es el de
    /// <see cref="ProductoDTO.StockProducto.CantidadDisponible"/> y el total el de <see cref="ProductoDTO.CalcularCantidadDisponibleTotal"/>.
    /// </summary>
    public static class ReglaDisponiblesProductos
    {
        /// <summary>Los de la ficha (ProductoService.LeerProducto los deja «medio-hardcoded»): ALG, REI y ALC.</summary>
        public static readonly IReadOnlyList<string> ALMACENES = new[]
        {
            Constantes.Productos.ALMACEN_POR_DEFECTO,
            Constantes.Productos.ALMACEN_TIENDA,
            Constantes.Almacenes.ALCOBENDAS
        };

        public const int MAXIMO_PRODUCTOS = 500;

        /// <summary>Lista limpia de productos: sin vacíos, sin espacios y sin repetir (sin distinguir mayúsculas), en el orden pedido.</summary>
        public static List<string> Normalizar(IEnumerable<string> productos)
        {
            return (productos ?? Enumerable.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static List<DisponibleProductoDTO> Montar(IEnumerable<string> productos, IEnumerable<string> almacenes,
            IEnumerable<CantidadesStockAlmacen> filas)
        {
            List<string> listaAlmacenes = (almacenes ?? Enumerable.Empty<string>()).ToList();
            Dictionary<string, CantidadesStockAlmacen> porClave = new Dictionary<string, CantidadesStockAlmacen>(StringComparer.OrdinalIgnoreCase);
            foreach (CantidadesStockAlmacen fila in filas ?? Enumerable.Empty<CantidadesStockAlmacen>())
            {
                if (fila == null)
                {
                    continue;
                }
                string clave = Clave(fila.Producto, fila.Almacen);
                if (porClave.TryGetValue(clave, out CantidadesStockAlmacen previa))
                {
                    previa.Stock += fila.Stock;
                    previa.PendienteEntregar += fila.PendienteEntregar;
                    previa.PendienteReposicion += fila.PendienteReposicion;
                }
                else
                {
                    porClave[clave] = new CantidadesStockAlmacen
                    {
                        Producto = fila.Producto,
                        Almacen = fila.Almacen,
                        Stock = fila.Stock,
                        PendienteEntregar = fila.PendienteEntregar,
                        PendienteReposicion = fila.PendienteReposicion
                    };
                }
            }

            List<DisponibleProductoDTO> resultado = new List<DisponibleProductoDTO>();
            foreach (string producto in Normalizar(productos))
            {
                List<ProductoDTO.StockProducto> stocks = listaAlmacenes
                    .Select(almacen =>
                    {
                        porClave.TryGetValue(Clave(producto, almacen), out CantidadesStockAlmacen c);
                        return new ProductoDTO.StockProducto
                        {
                            Almacen = almacen,
                            Stock = c?.Stock ?? 0,
                            PendienteEntregar = c?.PendienteEntregar ?? 0,
                            PendienteReposicion = c?.PendienteReposicion ?? 0
                        };
                    })
                    .ToList();
                resultado.Add(new DisponibleProductoDTO
                {
                    Producto = producto,
                    CantidadDisponibleTotal = ProductoDTO.CalcularCantidadDisponibleTotal(stocks),
                    Almacenes = stocks.Select(s => new DisponibleAlmacenDTO
                    {
                        Almacen = s.Almacen,
                        Stock = s.Stock,
                        PendienteEntregar = s.PendienteEntregar,
                        PendienteReposicion = s.PendienteReposicion,
                        CantidadDisponible = s.CantidadDisponible
                    }).ToList()
                });
            }
            return resultado;
        }

        private static string Clave(string producto, string almacen)
            => (producto?.Trim() ?? string.Empty) + "|" + (almacen?.Trim() ?? string.Empty);
    }

    public interface ILectorDisponiblesProductos
    {
        /// <summary>Las sumas por (producto, almacén) de las empresas 1 y 3; sin fila = todo a cero.</summary>
        List<CantidadesStockAlmacen> Leer(IReadOnlyList<string> productos, IReadOnlyList<string> almacenes);
    }

    /// <summary>
    /// Solo lectura, UNA consulta para todos los productos. Los mismos filtros que el stock de la ficha
    /// (<c>Kits.ProductoService.CalcularStockBase</c>): empresas 1 y su espejo 3; pendiente de entregar = líneas pendientes o en curso;
    /// pendiente de reposición = PreExtrProducto con traspaso.
    /// </summary>
    public class LectorDisponiblesProductosSql : ILectorDisponiblesProductos
    {
        internal const string SQL_PLANTILLA = @"
SELECT RTRIM(x.Producto) AS Producto, RTRIM(x.Almacen) AS Almacen,
       SUM(x.Stock) AS Stock, SUM(x.PendienteEntregar) AS PendienteEntregar, SUM(x.PendienteReposicion) AS PendienteReposicion
FROM (
    SELECT e.[Número] AS Producto, e.[Almacén] AS Almacen, CAST(ISNULL(e.Cantidad, 0) AS int) AS Stock, 0 AS PendienteEntregar, 0 AS PendienteReposicion
    FROM ExtractoProducto e WITH (NOLOCK)
    WHERE e.Empresa IN (@empresa, @espejo) AND e.[Almacén] IN ({ALMACENES}) AND e.[Número] IN ({PRODUCTOS})
    UNION ALL
    SELECT l.Producto, l.[Almacén], 0, CAST(ISNULL(l.Cantidad, 0) AS int), 0
    FROM LinPedidoVta l WITH (NOLOCK)
    WHERE l.Empresa IN (@empresa, @espejo) AND l.[Almacén] IN ({ALMACENES}) AND l.Producto IN ({PRODUCTOS}) AND l.Estado IN (@pendiente, @enCurso)
    UNION ALL
    SELECT r.[Número], r.[Almacén], 0, 0, CAST(ISNULL(r.Cantidad, 0) AS int)
    FROM PreExtrProducto r WITH (NOLOCK)
    WHERE r.Empresa IN (@empresa, @espejo) AND r.[Almacén] IN ({ALMACENES}) AND r.[Número] IN ({PRODUCTOS}) AND r.[NºTraspaso] > 0
) x
GROUP BY RTRIM(x.Producto), RTRIM(x.Almacen)";

        private readonly string cadenaConexion;

        public LectorDisponiblesProductosSql(string cadenaConexion)
        {
            this.cadenaConexion = cadenaConexion ?? throw new ArgumentNullException(nameof(cadenaConexion));
        }

        public static LectorDisponiblesProductosSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new LectorDisponiblesProductosSql(origen.ConnectionString);
        }

        /// <summary>El SQL con un parámetro por producto (@p0…) y por almacén (@a0…).</summary>
        internal static string ConstruirSql(int numeroProductos, int numeroAlmacenes)
        {
            string productos = string.Join(", ", Enumerable.Range(0, numeroProductos).Select(i => "@p" + i));
            string almacenes = string.Join(", ", Enumerable.Range(0, numeroAlmacenes).Select(i => "@a" + i));
            return SQL_PLANTILLA.Replace("{PRODUCTOS}", productos).Replace("{ALMACENES}", almacenes);
        }

        public List<CantidadesStockAlmacen> Leer(IReadOnlyList<string> productos, IReadOnlyList<string> almacenes)
        {
            List<CantidadesStockAlmacen> filas = new List<CantidadesStockAlmacen>();
            if (productos == null || productos.Count == 0 || almacenes == null || almacenes.Count == 0)
            {
                return filas;
            }
            using (SqlConnection conexion = new SqlConnection(cadenaConexion))
            using (SqlCommand comando = new SqlCommand(ConstruirSql(productos.Count, almacenes.Count), conexion))
            {
                comando.Parameters.AddWithValue("@empresa", Constantes.Empresas.EMPRESA_POR_DEFECTO);
                comando.Parameters.AddWithValue("@espejo", Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO);
                comando.Parameters.AddWithValue("@pendiente", (int)Constantes.EstadosLineaVenta.PENDIENTE);
                comando.Parameters.AddWithValue("@enCurso", (int)Constantes.EstadosLineaVenta.EN_CURSO);
                for (int i = 0; i < productos.Count; i++)
                {
                    comando.Parameters.AddWithValue("@p" + i, productos[i]);
                }
                for (int i = 0; i < almacenes.Count; i++)
                {
                    comando.Parameters.AddWithValue("@a" + i, almacenes[i]);
                }
                conexion.Open();
                using (SqlDataReader lector = comando.ExecuteReader())
                {
                    while (lector.Read())
                    {
                        filas.Add(new CantidadesStockAlmacen
                        {
                            Producto = lector.GetString(0),
                            Almacen = lector.GetString(1),
                            Stock = lector.GetInt32(2),
                            PendienteEntregar = lector.GetInt32(3),
                            PendienteReposicion = lector.GetInt32(4)
                        });
                    }
                }
            }
            return filas;
        }
    }
}
