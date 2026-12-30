using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Text;

namespace NestoAPI.Infraestructure.Picking.Tandas
{
    /// <summary>Lo que hace falta saber de un pedido para marcarlo «Sale hoy (urgente)».</summary>
    public class PedidoSaleHoy
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        /// <summary>Líneas vivas de Algete sin picking.</summary>
        public int LineasSinPicking { get; set; }
        public int Unidades { get; set; }
        /// <summary>De ellas, las que tienen fecha de entrega posterior a hoy.</summary>
        public int LineasConFechaPosterior { get; set; }
    }

    /// <summary>La tabla dbo.PickingListaDia (fuera del EDMX, Scripts/PickingListaDia_Tandas.sql). Sustituible en los tests.</summary>
    public interface IRepositorioPickingListaDia
    {
        bool TablaExiste();
        List<FilaListaDia> Leer(DateTime dia);
        /// <summary>Añade los pedidos a la lista del día y la da por hecha (también sin pedidos), todo o nada. El que ya está pendiente no se repite.</summary>
        void Congelar(DateTime dia, IList<PedidoParaLista> pedidos, string usuario, DateTime ahora);
        /// <summary>Las filas que se quedaron «EnTanda» de una ejecución que no terminó vuelven a pendientes.</summary>
        void RecuperarHuerfanas(DateTime dia);
        void MarcarEnTanda(IEnumerable<int> ids, int tanda, DateTime ahora);
        void DevolverAPendiente(IEnumerable<int> ids);
        void MarcarSacados(IEnumerable<int> ids, int picking);
        void MarcarSinSalir(int id, string motivo);
        /// <summary>Pedidos que han cogido picking por cualquier camino: los que están en la lista del día, sacados.</summary>
        void MarcarSacadosPorPedido(DateTime dia, IEnumerable<ClavePedido> pedidos, int picking, DateTime ahora);
        PedidoSaleHoy LeerPedido(string empresa, int pedido, DateTime hoy);
        /// <summary>El último envío etiquetado hoy desde Algete para el cliente y contacto del pedido (también del propio pedido), o null.</summary>
        int? EnvioDeHoyDelCliente(string empresa, int pedido, DateTime hoy);
        /// <summary>«Sale hoy»: fecha de entrega a hoy en lo que la tuviera posterior, fila urgente en la lista y rastro, todo o nada.</summary>
        void SaleHoy(PedidoSaleHoy pedido, DateTime hoy, string usuario, DateTime ahora, string rastro);
    }

    public class RepositorioPickingListaDia : IRepositorioPickingListaDia
    {
        public const string TABLA = "PickingListaDia";
        /// <summary>Modificaciones.Tabla del rastro de «Sale hoy (urgente)».</summary>
        public const string TABLA_RASTRO = "PickingSaleHoy";

        internal const string SQL_LEER = "SELECT Id, RTRIM(Empresa) AS Empresa, Dia, Pedido, Orden, Unidades, Grupo, Estado, Tanda, Picking, Urgente, " +
            "Usuario, FechaAlta, FechaTanda, Motivo FROM dbo." + TABLA + " WHERE Dia = @dia ORDER BY Orden, Id";

        // El mismo filtro que RellenadorPickingService: líneas vivas de Algete sin picking
        private const string LINEAS_SIN_PICKING = "l.Empresa = @empresa AND l.[Número] = @pedido AND l.[Almacén] = @almacen AND l.Estado BETWEEN -1 AND 1 " +
            "AND (l.Picking IS NULL OR l.Picking = 0)";

        internal const string SQL_PEDIDO = "SELECT RTRIM(c.Empresa) AS Empresa, c.[Número] AS Pedido, " +
            "(SELECT COUNT(*) FROM dbo.LinPedidoVta l WHERE " + LINEAS_SIN_PICKING + ") AS LineasSinPicking, " +
            "(SELECT ISNULL(SUM(CASE WHEN l.TipoLinea = 1 AND l.Cantidad > l.Recoger THEN l.Cantidad - l.Recoger ELSE 0 END), 0) FROM dbo.LinPedidoVta l WHERE " +
                LINEAS_SIN_PICKING + ") AS Unidades, " +
            "(SELECT COUNT(*) FROM dbo.LinPedidoVta l WHERE " + LINEAS_SIN_PICKING + " AND l.[Fecha Entrega] > @hoy) AS LineasConFechaPosterior " +
            "FROM dbo.CabPedidoVta c WHERE c.Empresa = @empresa AND c.[Número] = @pedido";

        // Un solo lote: ExecuteSqlCommand lo mete en una transacción, así que o se hace todo o nada
        internal const string SQL_SALE_HOY = @"DECLARE @id int;
SELECT TOP 1 @id = Id FROM dbo.PickingListaDia WITH (UPDLOCK, HOLDLOCK)
    WHERE Dia = @hoy AND Empresa = @empresa AND Pedido = @pedido AND Estado IN ('Pendiente', 'EnTanda');
UPDATE l SET [Fecha Entrega] = @hoy FROM dbo.LinPedidoVta l WHERE " + LINEAS_SIN_PICKING + @" AND l.[Fecha Entrega] > @hoy;
IF @id IS NULL
    INSERT INTO dbo.PickingListaDia (Empresa, Dia, Pedido, Orden, Unidades, Estado, Urgente, Usuario, FechaAlta)
    SELECT @empresa, @hoy, @pedido, ISNULL(MAX(Orden), 0) + 1, @unidades, 'Pendiente', 1, @usuario, @ahora
    FROM dbo.PickingListaDia WITH (UPDLOCK, HOLDLOCK) WHERE Dia = @hoy;
ELSE
    UPDATE dbo.PickingListaDia SET Urgente = 1, Usuario = @usuario WHERE Id = @id;
INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@tabla, NULL, @rastro, @usuario);";

        private static readonly object candado = new object();
        private static bool existe;
        private static DateTime ultimaComprobacion = DateTime.MinValue;
        private static readonly TimeSpan cadaCuanto = TimeSpan.FromMinutes(1);

        private readonly Func<NVEntities> crearContexto;

        public RepositorioPickingListaDia(Func<NVEntities> crearContexto = null)
        {
            this.crearContexto = crearContexto ?? (() => new NVEntities());
        }

        public bool TablaExiste()
        {
            lock (candado)
            {
                if (existe || DateTime.Now - ultimaComprobacion < cadaCuanto)
                {
                    return existe;
                }
                try
                {
                    using (NVEntities db = crearContexto())
                    {
                        existe = db.Database.SqlQuery<int>("SELECT CASE WHEN OBJECT_ID(N'dbo." + TABLA + "', N'U') IS NULL THEN 0 ELSE 1 END").FirstOrDefault() == 1;
                    }
                    ultimaComprobacion = DateTime.Now;
                }
                catch
                {
                    // sin poder mirarlo, como si no estuviera; se vuelve a intentar en la siguiente llamada
                }
                return existe;
            }
        }

        public List<FilaListaDia> Leer(DateTime dia)
        {
            using (NVEntities db = crearContexto())
            {
                return db.Database.SqlQuery<FilaListaDia>(SQL_LEER, Fecha("@dia", dia)).ToList();
            }
        }

        public void Congelar(DateTime dia, IList<PedidoParaLista> pedidos, string usuario, DateTime ahora)
        {
            Ejecutar(SqlCongelar(pedidos ?? new List<PedidoParaLista>()), Fecha("@dia", dia), Texto("@usuario", usuario, 50), FechaHora("@ahora", ahora));
        }

        internal static string SqlCongelar(IList<PedidoParaLista> pedidos)
        {
            var sql = new StringBuilder("SET NOCOUNT ON;\nDECLARE @t TABLE (Empresa char(3) NOT NULL, Pedido int NOT NULL, Orden int NOT NULL, Unidades int NOT NULL, Grupo int NULL);\n");
            for (int i = 0; i < pedidos.Count; i += 100)
            {
                _ = sql.Append("INSERT INTO @t (Empresa, Pedido, Orden, Unidades, Grupo)\n")
                    .Append(string.Join("\nUNION ALL ", pedidos.Skip(i).Take(100).Select(p =>
                        "SELECT '" + (p.Empresa ?? string.Empty).Trim().Replace("'", "''") + "', " + Numero(p.Pedido) + ", " + Numero(p.Orden) + ", " +
                        Numero(p.Unidades) + ", " + (p.Grupo.HasValue ? Numero(p.Grupo.Value) : "NULL"))))
                    .Append(";\n");
            }
            // Los que ya estaban por un «Sale hoy» de antes de congelar conservan su fila (y su urgencia)
            _ = sql.Append(@"UPDATE l SET Unidades = t.Unidades, Grupo = t.Grupo FROM dbo.PickingListaDia l WITH (UPDLOCK, HOLDLOCK)
    INNER JOIN @t t ON t.Empresa = l.Empresa AND t.Pedido = l.Pedido WHERE l.Dia = @dia AND l.Estado = 'Pendiente';
INSERT INTO dbo.PickingListaDia (Empresa, Dia, Pedido, Orden, Unidades, Grupo, Estado, Urgente, Usuario, FechaAlta)
SELECT t.Empresa, @dia, t.Pedido, t.Orden, t.Unidades, t.Grupo, 'Pendiente', 0, @usuario, @ahora FROM @t t
WHERE NOT EXISTS (SELECT 1 FROM dbo.PickingListaDia l WITH (UPDLOCK, HOLDLOCK)
    WHERE l.Dia = @dia AND l.Empresa = t.Empresa AND l.Pedido = t.Pedido AND l.Estado IN ('Pendiente', 'EnTanda'));
INSERT INTO dbo.PickingListaDia (Empresa, Dia, Pedido, Orden, Unidades, Estado, Urgente, Usuario, FechaAlta)
SELECT '1', @dia, 0, 0, 0, 'Congelada', 0, @usuario, @ahora
WHERE NOT EXISTS (SELECT 1 FROM dbo.PickingListaDia WITH (UPDLOCK, HOLDLOCK) WHERE Dia = @dia AND Estado = 'Congelada');");
            return sql.ToString();
        }

        public void RecuperarHuerfanas(DateTime dia)
            => Ejecutar("UPDATE dbo." + TABLA + " SET Estado = 'Pendiente', Tanda = NULL, FechaTanda = NULL WHERE Dia = @dia AND Estado = 'EnTanda'", Fecha("@dia", dia));

        public void MarcarEnTanda(IEnumerable<int> ids, int tanda, DateTime ahora)
            => EjecutarEn(ids, "UPDATE dbo." + TABLA + " SET Estado = 'EnTanda', Tanda = @tanda, FechaTanda = @ahora WHERE Estado = 'Pendiente' AND Id IN ({0})",
                () => new[] { Entero("@tanda", tanda), FechaHora("@ahora", ahora) });

        public void DevolverAPendiente(IEnumerable<int> ids)
            => EjecutarEn(ids, "UPDATE dbo." + TABLA + " SET Estado = 'Pendiente', Tanda = NULL, FechaTanda = NULL WHERE Estado = 'EnTanda' AND Id IN ({0})",
                () => new SqlParameter[0]);

        public void MarcarSacados(IEnumerable<int> ids, int picking)
            => EjecutarEn(ids, "UPDATE dbo." + TABLA + " SET Estado = 'Sacado', Picking = @picking, Motivo = NULL WHERE Id IN ({0})",
                () => new[] { Entero("@picking", picking) });

        public void MarcarSinSalir(int id, string motivo)
            => Ejecutar("UPDATE dbo." + TABLA + " SET Estado = 'SinSalir', Motivo = @motivo WHERE Id = @id AND Estado <> 'Sacado'",
                Entero("@id", id), Texto("@motivo", motivo, 500));

        public void MarcarSacadosPorPedido(DateTime dia, IEnumerable<ClavePedido> pedidos, int picking, DateTime ahora)
        {
            foreach (IGrouping<string, ClavePedido> empresa in (pedidos ?? Enumerable.Empty<ClavePedido>()).GroupBy(p => p.Empresa))
            {
                EjecutarEn(empresa.Select(p => p.Pedido), "UPDATE dbo." + TABLA + " SET Estado = 'Sacado', Picking = @picking, Motivo = NULL, FechaTanda = @ahora " +
                    "WHERE Dia = @dia AND Empresa = @empresa AND Estado <> 'Sacado' AND Pedido IN ({0})",
                    () => new[] { Fecha("@dia", dia), Texto("@empresa", empresa.Key, 3), Entero("@picking", picking), FechaHora("@ahora", ahora) });
            }
        }

        public PedidoSaleHoy LeerPedido(string empresa, int pedido, DateTime hoy)
        {
            using (NVEntities db = crearContexto())
            {
                return db.Database.SqlQuery<PedidoSaleHoy>(SQL_PEDIDO, Texto("@empresa", empresa?.Trim(), 3), Entero("@pedido", pedido), Fecha("@hoy", hoy),
                    Texto("@almacen", Constantes.Productos.ALMACEN_POR_DEFECTO, 3)).FirstOrDefault();
            }
        }

        public int? EnvioDeHoyDelCliente(string empresa, int pedido, DateTime hoy)
        {
            using (NVEntities db = crearContexto())
            {
                return db.Database.SqlQuery<int?>(PedidosVenta.AvisoEnvioTramitadoHoy.SQL_ENVIO_DEL_CLIENTE_DEL_PEDIDO, Texto("@empresa", empresa?.Trim(), 3),
                    Entero("@pedido", pedido), Fecha("@hoy", hoy), Texto("@almacen", Constantes.Productos.ALMACEN_POR_DEFECTO, 3),
                    Texto("@genericos", "," + string.Join(",", Constantes.ClientesEspeciales.ClientesFacturaSimplificada) + ",", 500)).FirstOrDefault();
            }
        }

        public void SaleHoy(PedidoSaleHoy pedido, DateTime hoy, string usuario, DateTime ahora, string rastro)
            => Ejecutar(SQL_SALE_HOY, Texto("@empresa", pedido.Empresa, 3), Entero("@pedido", pedido.Pedido), Entero("@unidades", pedido.Unidades),
                Fecha("@hoy", hoy), Texto("@almacen", Constantes.Productos.ALMACEN_POR_DEFECTO, 3), Texto("@usuario", usuario, 50), FechaHora("@ahora", ahora),
                Texto("@tabla", TABLA_RASTRO, 50), new SqlParameter("@rastro", SqlDbType.NVarChar, -1) { Value = (object)rastro ?? DBNull.Value });

        private void EjecutarEn(IEnumerable<int> ids, string sql, Func<SqlParameter[]> parametros)
        {
            List<int> lista = (ids ?? Enumerable.Empty<int>()).Distinct().ToList();
            if (lista.Count > 0)
            {
                Ejecutar(string.Format(CultureInfo.InvariantCulture, sql, string.Join(",", lista.Select(Numero))), parametros());
            }
        }

        private void Ejecutar(string sql, params SqlParameter[] parametros)
        {
            using (NVEntities db = crearContexto())
            {
                _ = db.Database.ExecuteSqlCommand(sql, parametros.Cast<object>().ToArray());
            }
        }

        private static string Numero(int n) => n.ToString(CultureInfo.InvariantCulture);

        private static SqlParameter Entero(string nombre, int valor) => new SqlParameter(nombre, SqlDbType.Int) { Value = valor };

        private static SqlParameter Fecha(string nombre, DateTime valor) => new SqlParameter(nombre, SqlDbType.DateTime) { Value = valor.Date };

        private static SqlParameter FechaHora(string nombre, DateTime valor) => new SqlParameter(nombre, SqlDbType.DateTime) { Value = valor };

        private static SqlParameter Texto(string nombre, string valor, int largo) => new SqlParameter(nombre, SqlDbType.VarChar, largo)
        {
            Value = valor == null ? (object)DBNull.Value : valor.Length > largo ? valor.Substring(0, largo) : valor
        };
    }
}
