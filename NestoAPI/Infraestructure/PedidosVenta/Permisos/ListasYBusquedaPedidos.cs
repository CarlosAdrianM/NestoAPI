using NestoAPI.Infraestructure.Clientes.Origenes;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta.Permisos
{
    // Permisos de los pedidos (Carlos 02/12/26), corte 3: «los suyos» en las listas incluyen los que CREÓ el usuario, y la búsqueda por
    // cliente, teléfono o nombre con el alcance decidido en el servidor. Ver docs/claude/pedidos-venta.md.

    /// <summary>
    /// El filtro de vendedor de las listas (y de la búsqueda de quien no es de Tiendas ni de oficina), en una función para poder probarlo
    /// en memoria. Con <paramref name="numerosCreados"/> vacío la condición es EXACTAMENTE la de antes (mismo SQL, mismo plan); con números,
    /// se añade «OR c.Número IN (…)» con una lista corta de constantes.
    /// </summary>
    public static class FiltroPedidosDelUsuario
    {
        /// <summary>
        /// Sugerencia 1606 (Paloma, Carlos 04/12/26): «Solo mi cartera». Con la casilla marcada no se añaden los pedidos creados (ni se
        /// lee la tabla: null = la condición de siempre, la de su equipo); sin ella, los que devuelva <paramref name="leerCreados"/>.
        /// </summary>
        public static List<int> CreadosSegunCartera(bool soloCartera, Func<List<int>> leerCreados)
            => soloCartera || leerCreados == null ? null : leerCreados();

        public static IQueryable<CabPedidoVta> Aplicar(IQueryable<CabPedidoVta> cabeceras, IQueryable<VendedorPedidoGrupoProducto> grupos,
            List<string> vendedores, List<int> numerosCreados)
        {
            List<string> lista = vendedores ?? new List<string>();
            if (numerosCreados == null || numerosCreados.Count == 0)
            {
                return cabeceras.Where(c => lista.Contains(c.Vendedor)
                    || grupos.Any(v => v.Empresa == c.Empresa && v.Pedido == c.Número && lista.Contains(v.Vendedor)));
            }
            List<int> creados = numerosCreados;
            return cabeceras.Where(c => lista.Contains(c.Vendedor)
                || grupos.Any(v => v.Empresa == c.Empresa && v.Pedido == c.Número && lista.Contains(v.Vendedor))
                || creados.Contains(c.Número));
        }
    }

    /// <summary>
    /// Los números de pedido que CREÓ un usuario (dbo.PedidosVentaCreadores, índice por Usuario), acotados a lo que pide cada lista para
    /// que la lista de números sea corta. Sin la tabla, sin usuario o si algo falla: lista vacía (la lista sale como antes). Nunca lanza.
    /// </summary>
    public static class PedidosCreadosPorUsuario
    {
        /// <summary>Tope de números por consulta (la lista va como IN de constantes): el TOP (500) de cada SQL.</summary>
        public const int MAXIMO = 500;

        private const string TABLA = "dbo." + RegistroCreadorPedido.TABLA;

        /// <summary>La lista de pendientes: los que aún tienen alguna línea pendiente o en curso.</summary>
        internal const string SQL_PENDIENTES = "SELECT TOP (500) p.Numero FROM " + TABLA + " p WHERE p.Usuario = @Usuario " +
            "AND EXISTS (SELECT 1 FROM LinPedidoVta l WHERE l.Empresa = p.Empresa AND l.[Número] = p.Numero AND l.Estado BETWEEN -1 AND 1) " +
            "ORDER BY p.Numero DESC";

        /// <summary>La lista de presupuestos (o de otro estado): los que tienen alguna línea en ese estado.</summary>
        internal const string SQL_EN_ESTADO = "SELECT TOP (500) p.Numero FROM " + TABLA + " p WHERE p.Usuario = @Usuario " +
            "AND EXISTS (SELECT 1 FROM LinPedidoVta l WHERE l.Empresa = p.Empresa AND l.[Número] = p.Numero AND l.Estado = @Estado) " +
            "ORDER BY p.Numero DESC";

        /// <summary>La lista de la ficha del cliente: los de ese cliente.</summary>
        internal const string SQL_DE_CLIENTE = "SELECT TOP (500) p.Numero FROM " + TABLA + " p " +
            "INNER JOIN CabPedidoVta c ON c.Empresa = p.Empresa AND c.[Número] = p.Numero " +
            "WHERE p.Usuario = @Usuario AND c.[Nº Cliente] = @Cliente ORDER BY p.Numero DESC";

        public static List<int> Pendientes(NVEntities db, string usuario)
            => Leer(db, usuario, SQL_PENDIENTES, "pendientes");

        public static List<int> EnEstado(NVEntities db, string usuario, int estado)
            => Leer(db, usuario, SQL_EN_ESTADO, "en estado " + estado, new SqlParameter("@Estado", estado));

        public static List<int> DeCliente(NVEntities db, string usuario, string cliente)
            => string.IsNullOrWhiteSpace(cliente) ? new List<int>()
                : Leer(db, usuario, SQL_DE_CLIENTE, "del cliente " + cliente.Trim(), new SqlParameter("@Cliente", cliente.Trim()));

        /// <summary>Los de una empresa y alguno de esos clientes (la búsqueda). Un parámetro por cliente.</summary>
        public static List<int> DeClientes(NVEntities db, string usuario, string empresa, List<string> clientes)
        {
            if (clientes == null || clientes.Count == 0)
            {
                return new List<int>();
            }
            var parametros = new List<SqlParameter>
            {
                new SqlParameter("@Empresa", (empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO).Trim())
            };
            var nombres = new List<string>();
            for (int i = 0; i < clientes.Count; i++)
            {
                nombres.Add("@c" + i);
                parametros.Add(new SqlParameter("@c" + i, clientes[i]?.Trim() ?? string.Empty));
            }
            string sql = "SELECT TOP (500) p.Numero FROM " + TABLA + " p " +
                "INNER JOIN CabPedidoVta c ON c.Empresa = p.Empresa AND c.[Número] = p.Numero " +
                "WHERE p.Usuario = @Usuario AND p.Empresa = @Empresa AND c.[Nº Cliente] IN (" + string.Join(", ", nombres) + ") ORDER BY p.Numero DESC";
            return Leer(db, usuario, sql, "de la búsqueda", parametros.ToArray());
        }

        private static List<int> Leer(NVEntities db, string usuario, string sql, string que, params SqlParameter[] parametros)
        {
            string quien = RegistroCreadorPedido.Normalizar(usuario);
            if (db == null || quien == null)
            {
                return new List<int>();
            }
            try
            {
                if (!TablaCreadoresPedido.Existe(db))
                {
                    return new List<int>();
                }
                var todos = new List<SqlParameter> { new SqlParameter("@Usuario", quien) };
                todos.AddRange(parametros ?? new SqlParameter[0]);
                return db.Database.SqlQuery<int>(sql, todos.Cast<object>().ToArray()).ToList();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Permisos de pedidos] No se han podido leer los pedidos {que} que creó {quien}; la lista sale sin ellos. {ex.Message}", ex));
                return new List<int>();
            }
        }
    }

    public enum TipoBusquedaPedidos
    {
        NoValida,
        Cliente,
        Telefono,
        Nombre
    }

    public class CriterioBusquedaPedidos
    {
        public TipoBusquedaPedidos Tipo { get; set; }
        public string Valor { get; set; }
        /// <summary>Si no vale, por qué (de usted).</summary>
        public string Motivo { get; set; }
    }

    /// <summary>
    /// LA REGLA (pura) de la búsqueda de pedidos: qué ha escrito el usuario. Solo cifras (con espacios, puntos, guiones, paréntesis o «+»):
    /// con 9 o más (quitado el prefijo 34/0034) es un TELÉFONO (las 9 últimas, contra los teléfonos de la ficha sin espacios); con menos, un
    /// NÚMERO DE CLIENTE exacto. Con letras, un trozo del NOMBRE de al menos <see cref="MINIMO_NOMBRE"/> caracteres.
    /// </summary>
    public static class ReglaBusquedaPedidos
    {
        public const int MINIMO_NOMBRE = 3;
        public const int MAXIMO_CLIENTES = 50;
        public const int MAXIMO_RESULTADOS = 50;
        public const int CIFRAS_TELEFONO = 9;

        public const string MOTIVO_VACIO = "Escriba un número de cliente, un teléfono o al menos 3 letras del nombre del cliente.";

        public static CriterioBusquedaPedidos Clasificar(string texto)
        {
            string limpio = texto?.Trim() ?? string.Empty;
            if (limpio.Length == 0)
            {
                return NoValida(MOTIVO_VACIO);
            }
            string sinSeparadores = new string(limpio.Where(ch => !char.IsWhiteSpace(ch) && ch != '.' && ch != '-' && ch != '(' && ch != ')' && ch != '+').ToArray());
            if (sinSeparadores.Length > 0 && sinSeparadores.All(char.IsDigit))
            {
                (string _, string paraBuscar) = LectorLeadsMeta.NormalizarTelefono(sinSeparadores);
                string digitos = sinSeparadores.StartsWith("00") ? sinSeparadores.Substring(2) : sinSeparadores;
                if (digitos.Length == 11 && digitos.StartsWith("34"))
                {
                    digitos = digitos.Substring(2);
                }
                if (digitos.Length >= CIFRAS_TELEFONO && paraBuscar != null)
                {
                    return new CriterioBusquedaPedidos { Tipo = TipoBusquedaPedidos.Telefono, Valor = paraBuscar };
                }
                return new CriterioBusquedaPedidos { Tipo = TipoBusquedaPedidos.Cliente, Valor = sinSeparadores };
            }
            if (limpio.Length < MINIMO_NOMBRE)
            {
                return NoValida(MOTIVO_VACIO);
            }
            return new CriterioBusquedaPedidos { Tipo = TipoBusquedaPedidos.Nombre, Valor = limpio };
        }

        private static CriterioBusquedaPedidos NoValida(string motivo)
            => new CriterioBusquedaPedidos { Tipo = TipoBusquedaPedidos.NoValida, Motivo = motivo };

        /// <summary>Los clientes que casan con el criterio (consulta; sin ejecutar).</summary>
        public static IQueryable<string> Clientes(IQueryable<Cliente> clientes, string empresa, CriterioBusquedaPedidos criterio)
        {
            string empresaCliente = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            string valor = criterio?.Valor ?? string.Empty;
            IQueryable<Cliente> deLaEmpresa = clientes.Where(c => c.Empresa == empresaCliente);
            switch (criterio?.Tipo)
            {
                case TipoBusquedaPedidos.Cliente:
                    deLaEmpresa = deLaEmpresa.Where(c => c.Nº_Cliente == valor);
                    break;
                case TipoBusquedaPedidos.Telefono:
                    deLaEmpresa = deLaEmpresa.Where(c => c.Teléfono.Replace(" ", "").Replace(".", "").Replace("-", "").Contains(valor));
                    break;
                case TipoBusquedaPedidos.Nombre:
                    deLaEmpresa = deLaEmpresa.Where(c => c.Nombre.Contains(valor));
                    break;
                default:
                    return deLaEmpresa.Where(c => false).Select(c => c.Nº_Cliente);
            }
            return deLaEmpresa.Select(c => c.Nº_Cliente).Distinct();
        }

        /// <summary>
        /// El ALCANCE, decidido con el token: Tiendas y los grupos de oficina, cualquier pedido; los demás (también la centralita), solo los
        /// suyos (vendedor o equipo, por cabecera o grupo, o creados por él). Null = nada que buscar (ni vendedor ni pedidos creados).
        /// </summary>
        public static IQueryable<CabPedidoVta> Alcance(IQueryable<CabPedidoVta> cabeceras, IQueryable<VendedorPedidoGrupoProducto> grupos,
            UsuarioAccesoPedido usuario, List<int> numerosCreados)
        {
            if (ReglaAccesoPedido.PuedeConCualquierPedido(usuario))
            {
                return cabeceras;
            }
            if (usuario == null || usuario.SinUsuario || usuario.EsClienteTienda)
            {
                return null;
            }
            List<string> equipo = ReglaAccesoPedido.EquipoCompleto(usuario);
            if (equipo.Count == 0 && (numerosCreados == null || numerosCreados.Count == 0))
            {
                return null;
            }
            return FiltroPedidosDelUsuario.Aplicar(cabeceras, grupos, equipo, numerosCreados);
        }
    }
}
