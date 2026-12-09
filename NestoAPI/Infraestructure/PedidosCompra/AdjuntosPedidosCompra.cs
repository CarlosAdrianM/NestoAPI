using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Security.Cryptography;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    // ------------------------------------------------------------------------------------------------------------------
    // Adjuntos de los pedidos de compra (Carlos 09/12/26): el PDF de la factura del proveedor (y cualquier otro PDF o imagen) colgado del
    // pedido, para CUALQUIER proveedor. Nace con las facturas de Meta Ads (ServicioFacturasMeta guarda ahí el PDF de cada factura que
    // registra), pero se suben y se leen igual para los demás. Tabla dbo.PedidosCompraAdjuntos fuera del EDMX
    // (Scripts/PedidosCompraAdjuntos_FacturasMeta.sql); sin ella, lo nuevo responde 503 SIN_TABLA. Patrón de NovedadesAdjuntos (#616): mismo
    // validador (PDF e imágenes, 10 MB) y el contenido nunca viaja en los listados.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Un adjunto sin el contenido (lo que viaja en los listados).</summary>
    public class AdjuntoPedidoCompraDTO
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Nombre { get; set; }
        public string TipoContenido { get; set; }
        public int Tamano { get; set; }
        /// <summary>SHA-256 del contenido en hexadecimal (64 caracteres, minúsculas).</summary>
        public string Huella { get; set; }
        /// <summary>«Manual» (subido a mano) o «FacturaMeta».</summary>
        public string Origen { get; set; }
        public string NumeroFacturaProveedor { get; set; }
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
    }

    /// <summary>Un adjunto con su contenido (la descarga).</summary>
    public class AdjuntoPedidoCompraContenido : AdjuntoPedidoCompraDTO
    {
        public byte[] Contenido { get; set; }
    }

    /// <summary>Un adjunto a grabar.</summary>
    public class AdjuntoPedidoCompraNuevo
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Nombre { get; set; }
        public string TipoContenido { get; set; }
        public byte[] Contenido { get; set; }
        public string Origen { get; set; }
        public string NumeroFacturaProveedor { get; set; }
        public string Usuario { get; set; }
    }

    public static class OrigenesAdjuntoPedidoCompra
    {
        public const string MANUAL = "Manual";
        public const string FACTURA_META = "FacturaMeta";
    }

    /// <summary>Puro: huella SHA-256 en hexadecimal (minúsculas).</summary>
    public static class HuellaAdjunto
    {
        public static string Calcular(byte[] contenido)
        {
            if (contenido == null)
            {
                return null;
            }
            using (SHA256 sha = SHA256.Create())
            {
                return string.Concat(sha.ComputeHash(contenido).Select(b => b.ToString("x2")));
            }
        }
    }

    public interface IRepositorioAdjuntosPedidosCompra
    {
        bool ExisteTabla();
        bool ExistePedido(string empresa, int pedido);
        /// <summary>Sin el contenido, por fecha.</summary>
        List<AdjuntoPedidoCompraDTO> Listar(string empresa, int pedido);
        /// <summary>Null si no existe o es de otro pedido.</summary>
        AdjuntoPedidoCompraContenido Leer(string empresa, int pedido, int id);
        AdjuntoPedidoCompraDTO Crear(AdjuntoPedidoCompraNuevo adjunto);
        /// <summary>Borra y deja rastro en Modificaciones (Tabla «PedidoCompraAdjunto»), en una transacción. Null si no existía.</summary>
        AdjuntoPedidoCompraDTO Borrar(string empresa, int pedido, int id, string usuario);
    }

    /// <summary>El SQL de dbo.PedidosCompraAdjuntos. Los métodos estáticos van dentro de la transacción del llamante (el registro de Meta).</summary>
    public class RepositorioAdjuntosPedidosCompraSql : IRepositorioAdjuntosPedidosCompra
    {
        public const string TABLA_MODIFICACIONES = "PedidoCompraAdjunto";

        internal const string SQL_EXISTE_TABLA = "SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.PedidosCompraAdjuntos', N'U') IS NULL THEN 0 ELSE 1 END AS bit)";

        private const string COLUMNAS = "Id, RTRIM(Empresa) AS Empresa, Pedido, Nombre, TipoContenido, Tamano, Huella, Origen, NumeroFacturaProveedor, Usuario, Fecha";

        internal const string SQL_LISTAR = "SELECT " + COLUMNAS + " FROM dbo.PedidosCompraAdjuntos WHERE Empresa = @empresa AND Pedido = @pedido ORDER BY Fecha, Id";

        internal const string SQL_LEER = "SELECT " + COLUMNAS + ", Contenido FROM dbo.PedidosCompraAdjuntos WHERE Empresa = @empresa AND Pedido = @pedido AND Id = @id";

        internal const string SQL_INSERTAR = @"
INSERT INTO dbo.PedidosCompraAdjuntos (Empresa, Pedido, Nombre, TipoContenido, Tamano, Huella, Contenido, Origen, NumeroFacturaProveedor, Usuario)
OUTPUT INSERTED.Id, RTRIM(INSERTED.Empresa) AS Empresa, INSERTED.Pedido, INSERTED.Nombre, INSERTED.TipoContenido, INSERTED.Tamano, INSERTED.Huella,
       INSERTED.Origen, INSERTED.NumeroFacturaProveedor, INSERTED.Usuario, INSERTED.Fecha
VALUES (@empresa, @pedido, @nombre, @tipo, @tamano, @huella, @contenido, @origen, @factura, @usuario)";

        /// <summary>El pedido donde ya está una factura (por número de factura del proveedor o por la huella del PDF), o null.</summary>
        internal const string SQL_BUSCAR_FACTURA = @"
SELECT TOP 1 " + COLUMNAS + @" FROM dbo.PedidosCompraAdjuntos
WHERE (@factura IS NOT NULL AND NumeroFacturaProveedor = @factura) OR Huella = @huella
ORDER BY Id";

        internal const string SQL_EXISTE_PEDIDO = "SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM CabPedidoCmp WHERE Empresa = @empresa AND [Número] = @pedido) THEN 1 ELSE 0 END AS bit)";

        public bool ExisteTabla()
        {
            using (var db = new NVEntities())
            {
                return ExisteTabla(db);
            }
        }

        public static bool ExisteTabla(NVEntities db) => db.Database.SqlQuery<bool>(SQL_EXISTE_TABLA).Single();

        public bool ExistePedido(string empresa, int pedido)
        {
            using (var db = new NVEntities())
            {
                return db.Database.SqlQuery<bool>(SQL_EXISTE_PEDIDO, Empresa(empresa), Pedido(pedido)).Single();
            }
        }

        public List<AdjuntoPedidoCompraDTO> Listar(string empresa, int pedido)
        {
            using (var db = new NVEntities())
            {
                return db.Database.SqlQuery<AdjuntoPedidoCompraDTO>(SQL_LISTAR, Empresa(empresa), Pedido(pedido)).ToList();
            }
        }

        public AdjuntoPedidoCompraContenido Leer(string empresa, int pedido, int id)
        {
            using (var db = new NVEntities())
            {
                return db.Database.SqlQuery<AdjuntoPedidoCompraContenido>(SQL_LEER, Empresa(empresa), Pedido(pedido), new SqlParameter("@id", id))
                    .FirstOrDefault();
            }
        }

        public AdjuntoPedidoCompraDTO Crear(AdjuntoPedidoCompraNuevo adjunto)
        {
            using (var db = new NVEntities())
            {
                return Insertar(db, adjunto);
            }
        }

        /// <summary>Dentro de la transacción que tenga abierta <paramref name="db"/>.</summary>
        public static AdjuntoPedidoCompraDTO Insertar(NVEntities db, AdjuntoPedidoCompraNuevo a)
        {
            return db.Database.SqlQuery<AdjuntoPedidoCompraDTO>(SQL_INSERTAR,
                Empresa(a.Empresa), Pedido(a.Pedido),
                new SqlParameter("@nombre", SqlDbType.NVarChar, 200) { Value = Recortar(a.Nombre, 200) ?? "adjunto" },
                new SqlParameter("@tipo", SqlDbType.VarChar, 100) { Value = Recortar(a.TipoContenido, 100) ?? "application/octet-stream" },
                new SqlParameter("@tamano", SqlDbType.Int) { Value = a.Contenido.Length },
                new SqlParameter("@huella", SqlDbType.Char, 64) { Value = HuellaAdjunto.Calcular(a.Contenido) },
                new SqlParameter("@contenido", SqlDbType.VarBinary, -1) { Value = a.Contenido },
                new SqlParameter("@origen", SqlDbType.VarChar, 20) { Value = Recortar(a.Origen, 20) ?? OrigenesAdjuntoPedidoCompra.MANUAL },
                new SqlParameter("@factura", SqlDbType.NVarChar, 50) { Value = (object)Recortar(a.NumeroFacturaProveedor, 50) ?? DBNull.Value },
                new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = Recortar(a.Usuario, 50) ?? UsuarioAuditoriaHelper.DESCONOCIDO })
                .Single();
        }

        /// <summary>Dentro de la transacción que tenga abierta <paramref name="db"/>. Sin la tabla, null.</summary>
        public static AdjuntoPedidoCompraDTO BuscarFactura(NVEntities db, string numeroFactura, string huella)
        {
            if (!ExisteTabla(db))
            {
                return null;
            }
            return db.Database.SqlQuery<AdjuntoPedidoCompraDTO>(SQL_BUSCAR_FACTURA,
                new SqlParameter("@factura", SqlDbType.NVarChar, 50) { Value = (object)Recortar(numeroFactura, 50) ?? DBNull.Value },
                new SqlParameter("@huella", SqlDbType.Char, 64) { Value = (object)huella ?? DBNull.Value })
                .FirstOrDefault();
        }

        public AdjuntoPedidoCompraDTO Borrar(string empresa, int pedido, int id, string usuario)
        {
            using (var db = new NVEntities())
            using (var transaccion = db.Database.BeginTransaction())
            {
                AdjuntoPedidoCompraDTO borrado = db.Database.SqlQuery<AdjuntoPedidoCompraDTO>(
                    "DELETE FROM dbo.PedidosCompraAdjuntos OUTPUT DELETED.Id, RTRIM(DELETED.Empresa) AS Empresa, DELETED.Pedido, DELETED.Nombre, " +
                    "DELETED.TipoContenido, DELETED.Tamano, DELETED.Huella, DELETED.Origen, DELETED.NumeroFacturaProveedor, DELETED.Usuario, DELETED.Fecha " +
                    "WHERE Empresa = @empresa AND Pedido = @pedido AND Id = @id",
                    Empresa(empresa), Pedido(pedido), new SqlParameter("@id", id)).FirstOrDefault();
                if (borrado == null)
                {
                    transaccion.Rollback();
                    return null;
                }
                ApuntarModificacion(db, TABLA_MODIFICACIONES,
                    $"Pedido {borrado.Pedido} (empresa {borrado.Empresa}), adjunto {borrado.Id} «{borrado.Nombre}» ({borrado.Tamano} bytes, {borrado.Origen}" +
                    (string.IsNullOrEmpty(borrado.NumeroFacturaProveedor) ? string.Empty : $", factura {borrado.NumeroFacturaProveedor}") +
                    $", huella {borrado.Huella}, subido por {borrado.Usuario} el {borrado.Fecha:dd/MM/yyyy HH:mm})",
                    "Borrado", usuario);
                transaccion.Commit();
                return borrado;
            }
        }

        /// <summary>Rastro en Modificaciones dentro de la transacción de <paramref name="db"/>.</summary>
        public static void ApuntarModificacion(NVEntities db, string tabla, string anterior, string nuevo, string usuario)
        {
            _ = db.Database.ExecuteSqlCommand("INSERT INTO Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@tabla, @anterior, @nuevo, @usuario)",
                new SqlParameter("@tabla", SqlDbType.NVarChar, 50) { Value = tabla },
                new SqlParameter("@anterior", SqlDbType.NVarChar, -1) { Value = (object)anterior ?? DBNull.Value },
                new SqlParameter("@nuevo", SqlDbType.NVarChar, -1) { Value = (object)nuevo ?? DBNull.Value },
                new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = Recortar(usuario, 50) ?? UsuarioAuditoriaHelper.DESCONOCIDO });
        }

        private static SqlParameter Empresa(string empresa) => new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = (object)empresa?.Trim() ?? DBNull.Value };
        private static SqlParameter Pedido(int pedido) => new SqlParameter("@pedido", SqlDbType.Int) { Value = pedido };

        internal static string Recortar(string texto, int longitud)
        {
            if (string.IsNullOrWhiteSpace(texto))
            {
                return null;
            }
            string limpio = texto.Trim();
            return limpio.Length <= longitud ? limpio : limpio.Substring(0, longitud);
        }
    }
}
