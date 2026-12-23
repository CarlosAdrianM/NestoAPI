using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Security.Cryptography;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    // ------------------------------------------------------------------------------------------------------------------
    // Documentos de proveedor (antes «adjuntos de los pedidos de compra», Carlos 09/12/26 y 10/12/26). La tabla sigue llamándose
    // dbo.PedidosCompraAdjuntos (hay código y filas), pero es LA TABLA DE DOCUMENTOS DE PROVEEDOR: cada fila es un documento (sobre todo LA
    // FACTURA DEL PROVEEDOR), anclado por Empresa + Proveedor + NumeroDocumentoProv (el número entero del proveedor), con enlaces opcionales a
    // Pedido, FacturaCmp y Asiento que se rellenan cuando se conocen. El PDF va al blob (contenedor privado documentos-proveedor, ruta por
    // contenido); la tabla se queda con los metadatos. Quién ve cada uno lo decide su Ambito (ReglaAmbitoDocumento). Nunca se borra: se quita
    // (borrado lógico con motivo y rastro en Modificaciones).
    //
    // La tabla pasa por cuatro estados (EstadoTablaDocumentos) y el código vale en todos: sin ella (503 SIN_TABLA); como la creó
    // Scripts/PedidosCompraAdjuntos_FacturasMeta.sql (el PDF en Contenido, sin ámbito: todas «Administracion», sin quitar); con
    // Scripts/DocumentosProveedor_Blob.sql (todo lo nuevo; lo viejo sigue en Contenido hasta migrarlo); y con
    // Scripts/DocumentosProveedor_QuitarContenido.sql (sin la columna Contenido). Se detecta con OBJECT_ID y COL_LENGTH, con caché.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Un documento sin el contenido (lo que viaja en los listados).</summary>
    public class AdjuntoPedidoCompraDTO
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        /// <summary>El pedido de compra, si lo tiene (una factura de acreedor puede no tenerlo).</summary>
        public int? Pedido { get; set; }
        public string Nombre { get; set; }
        public string TipoContenido { get; set; }
        public int Tamano { get; set; }
        /// <summary>SHA-256 del contenido en hexadecimal (64 caracteres, minúsculas).</summary>
        public string Huella { get; set; }
        /// <summary>«Manual» (subido a mano), «FacturaMeta» o «CorreoCompras» (llegó al buzón de Compras).</summary>
        public string Origen { get; set; }
        public string NumeroFacturaProveedor { get; set; }
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
        // ---- aditivos (10/12/26)
        /// <summary>Quién lo ve: «Compras», «Administracion», «Profesores»… (texto libre).</summary>
        public string Ambito { get; set; }
        public string Proveedor { get; set; }
        /// <summary>El número del documento del proveedor, entero (hasta 50).</summary>
        public string NumeroDocumentoProv { get; set; }
        /// <summary>Factura, Rectificativa, Albaran u Otro (texto libre; null si no se sabe).</summary>
        public string Tipo { get; set; }
        public string FacturaCmp { get; set; }
        public int? Asiento { get; set; }
        /// <summary>Si quien pregunta lo puede quitar (lo calcula la API para cada uno).</summary>
        public bool PuedeQuitar { get; set; }

        internal static AdjuntoPedidoCompraDTO De(FilaDocumentoProveedor f) => f == null ? null : new AdjuntoPedidoCompraDTO
        {
            Id = f.Id,
            Empresa = f.Empresa?.Trim(),
            Pedido = f.Pedido,
            Nombre = f.Nombre,
            TipoContenido = f.TipoContenido,
            Tamano = f.Tamano,
            Huella = f.Huella?.Trim(),
            Origen = f.Origen?.Trim(),
            NumeroFacturaProveedor = f.NumeroFacturaProveedor,
            Usuario = f.Usuario,
            Fecha = f.Fecha,
            Ambito = string.IsNullOrWhiteSpace(f.Ambito) ? AmbitosDocumento.DE_LAS_FILAS_SIN_AMBITO : f.Ambito.Trim(),
            Proveedor = f.Proveedor?.Trim(),
            NumeroDocumentoProv = f.NumeroDocumentoProv?.Trim(),
            Tipo = f.Tipo?.Trim(),
            FacturaCmp = f.FacturaCmp?.Trim(),
            Asiento = f.Asiento
        };
    }

    /// <summary>Una fila de la tabla sin el contenido (para SqlQuery: todas las columnas, siempre).</summary>
    public class FilaDocumentoProveedor
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public int? Pedido { get; set; }
        public string Nombre { get; set; }
        public string TipoContenido { get; set; }
        public int Tamano { get; set; }
        public string Huella { get; set; }
        public string Origen { get; set; }
        public string NumeroFacturaProveedor { get; set; }
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
        public string Ambito { get; set; }
        public string Proveedor { get; set; }
        public string NumeroDocumentoProv { get; set; }
        public string Tipo { get; set; }
        public string FacturaCmp { get; set; }
        public int? Asiento { get; set; }
        public string Contenedor { get; set; }
        public string RutaBlob { get; set; }
    }

    /// <summary>Una fila con el contenido de la columna (null si está en el blob o ya no hay columna).</summary>
    public class AdjuntoPedidoCompraContenido : FilaDocumentoProveedor
    {
        public byte[] Contenido { get; set; }
    }

    /// <summary>Un documento a grabar. El contenido siempre viene (de él salen el tamaño y la huella); se graba en la columna solo si no va al blob.</summary>
    public class AdjuntoPedidoCompraNuevo
    {
        public string Empresa { get; set; }
        public int? Pedido { get; set; }
        public string Nombre { get; set; }
        public string TipoContenido { get; set; }
        public byte[] Contenido { get; set; }
        public string Origen { get; set; }
        public string NumeroFacturaProveedor { get; set; }
        public string Usuario { get; set; }
        // ---- 10/12/26 (se graban con el script A; antes, se ignoran)
        public string Ambito { get; set; }
        /// <summary>Null = el del pedido (si lo hay).</summary>
        public string Proveedor { get; set; }
        public string NumeroDocumentoProv { get; set; }
        public string Tipo { get; set; }
        public string FacturaCmp { get; set; }
        public int? Asiento { get; set; }
        public string CorreoMensajeId { get; set; }
        /// <summary>Dónde quedó el contenido (de <see cref="PreparadorContenidoDocumento"/>). Sin ruta, va a la columna.</summary>
        public string Contenedor { get; set; }
        public string RutaBlob { get; set; }
    }

    public static class OrigenesAdjuntoPedidoCompra
    {
        public const string MANUAL = "Manual";
        public const string FACTURA_META = "FacturaMeta";
        /// <summary>Corte 3 (23/12/26): una factura que llegó como adjunto al buzón de Compras (sola o confirmada a mano).</summary>
        public const string CORREO_COMPRAS = "CorreoCompras";
    }

    public static class TiposDocumentoProveedor
    {
        public const string FACTURA = "Factura";
        public const string RECTIFICATIVA = "Rectificativa";
        public const string ALBARAN = "Albaran";
        public const string OTRO = "Otro";

        public static IReadOnlyList<string> Conocidos { get; } = new[] { FACTURA, RECTIFICATIVA, ALBARAN, OTRO };

        /// <summary>Como lo guardamos: el conocido si coincide sin tildes ni mayúsculas; si no, el texto (hasta 20). Null si vacío.</summary>
        public static string Normalizar(string tipo)
        {
            if (string.IsNullOrWhiteSpace(tipo))
            {
                return null;
            }
            string limpio = tipo.Trim();
            string conocido = Conocidos.FirstOrDefault(t => AmbitosDocumento.Iguales(t, limpio));
            return conocido ?? (limpio.Length <= 20 ? limpio : limpio.Substring(0, 20));
        }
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

    /// <summary>Lo que queda por pasar de la columna al blob.</summary>
    public class ResumenDocumentosPendientes
    {
        public int Documentos { get; set; }
        public long Bytes { get; set; }
    }

    /// <summary>Un documento quitado (borrado lógico).</summary>
    public class DocumentoQuitado
    {
        public FilaDocumentoProveedor Fila { get; set; }
    }

    public interface IRepositorioAdjuntosPedidosCompra
    {
        /// <summary>Con caché: cuando ya está en el último estado no se vuelve a preguntar.</summary>
        EstadoTablaDocumentos Estado();
        bool ExisteTabla();
        bool ExistePedido(string empresa, int pedido);
        /// <summary>Sin el contenido, por fecha, sin los quitados. Todos: el filtro por ámbito lo hace el servicio.</summary>
        List<FilaDocumentoProveedor> Listar(string empresa, int pedido);
        /// <summary>Por la clave de anclaje (empresa + proveedor y, si viene, número). Sin los quitados. Solo con el script A.</summary>
        List<FilaDocumentoProveedor> BuscarPorDocumento(string empresa, string proveedor, string numero);
        /// <summary>Con el contenido de la columna si lo tiene. Null si no existe o está quitado.</summary>
        AdjuntoPedidoCompraContenido Leer(int id);
        FilaDocumentoProveedor Crear(AdjuntoPedidoCompraNuevo adjunto);
        /// <summary>Borrado lógico + rastro en Modificaciones (Tabla «PedidoCompraAdjunto»), en una transacción. Null si no existía o ya estaba quitado.</summary>
        FilaDocumentoProveedor Quitar(int id, string usuario, string motivo);
        ResumenDocumentosPendientes ContarPendientes();
        /// <summary>Los primeros <paramref name="maximo"/> con el contenido aún en la columna y sin blob.</summary>
        List<AdjuntoPedidoCompraContenido> LeerPendientes(int maximo);
        /// <summary>
        /// En una transacción con UPDLOCK/HOLDLOCK: si la fila sigue con contenido, sin blob y con esa huella, fija contenedor y ruta y vacía
        /// la columna. false si otra pasada se adelantó (no toca nada).
        /// </summary>
        bool RegistrarMigrado(int id, string huella, string contenedor, string ruta);
    }

    /// <summary>El SQL de dbo.PedidosCompraAdjuntos. Los métodos estáticos van dentro de la transacción del llamante (el registro de Meta).</summary>
    public class RepositorioAdjuntosPedidosCompraSql : IRepositorioAdjuntosPedidosCompra
    {
        public const string TABLA_MODIFICACIONES = "PedidoCompraAdjunto";
        internal static readonly TimeSpan REPETIR_ESTADO = TimeSpan.FromMinutes(5);

        internal const string SQL_EXISTE_TABLA = "SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.PedidosCompraAdjuntos', N'U') IS NULL THEN 0 ELSE 1 END AS bit)";

        internal const string SQL_ESTADO = @"SELECT
 CAST(CASE WHEN OBJECT_ID(N'dbo.PedidosCompraAdjuntos', N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS Tabla,
 CAST(CASE WHEN COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'RutaBlob') IS NULL OR COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Ambito') IS NULL
           OR COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Borrado') IS NULL THEN 0 ELSE 1 END AS bit) AS ColumnasBlob,
 CAST(CASE WHEN COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Contenido') IS NULL THEN 0 ELSE 1 END AS bit) AS ColumnaContenido";

        private const string COLUMNAS_COMUNES = "Id, RTRIM(Empresa) AS Empresa, CAST(Pedido AS int) AS Pedido, Nombre, TipoContenido, Tamano, Huella, Origen, " +
            "NumeroFacturaProveedor, Usuario, Fecha";

        /// <summary>Antes del script A: lo nuevo con su valor de siempre («Administracion», sin blob).</summary>
        internal const string COLUMNAS_ORIGINAL = COLUMNAS_COMUNES +
            ", CAST('" + AmbitosDocumento.DE_LAS_FILAS_SIN_AMBITO + "' AS varchar(30)) AS Ambito, CAST(NULL AS varchar(10)) AS Proveedor, " +
            "CAST(NumeroFacturaProveedor AS nvarchar(50)) AS NumeroDocumentoProv, CAST(NULL AS varchar(20)) AS Tipo, CAST(NULL AS varchar(10)) AS FacturaCmp, " +
            "CAST(NULL AS int) AS Asiento, CAST(NULL AS varchar(63)) AS Contenedor, CAST(NULL AS varchar(400)) AS RutaBlob";

        internal const string COLUMNAS_NUEVAS = COLUMNAS_COMUNES +
            ", ISNULL(Ambito, '" + AmbitosDocumento.DE_LAS_FILAS_SIN_AMBITO + "') AS Ambito, RTRIM(Proveedor) AS Proveedor, NumeroDocumentoProv, Tipo, " +
            "RTRIM(FacturaCmp) AS FacturaCmp, Asiento, Contenedor, RutaBlob";

        internal const string SQL_EXISTE_PEDIDO = "SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM CabPedidoCmp WHERE Empresa = @empresa AND [Número] = @pedido) THEN 1 ELSE 0 END AS bit)";

        private static readonly object candadoEstado = new object();
        private static EstadoTablaDocumentos? estadoVisto;
        private static DateTime estadoCaduca;

        // ------------------------------------------------------------------ estado de la tabla

        public EstadoTablaDocumentos Estado()
        {
            lock (candadoEstado)
            {
                if (estadoVisto.HasValue && (estadoVisto == EstadoTablaDocumentos.SinContenido || DateTime.UtcNow < estadoCaduca))
                {
                    return estadoVisto.Value;
                }
            }
            using (var db = new NVEntities())
            {
                return Estado(db);
            }
        }

        /// <summary>Con caché (5 minutos; el último estado, para siempre). Dentro de la transacción de <paramref name="db"/> si la hay.</summary>
        public static EstadoTablaDocumentos Estado(NVEntities db)
        {
            lock (candadoEstado)
            {
                if (estadoVisto.HasValue && (estadoVisto == EstadoTablaDocumentos.SinContenido || DateTime.UtcNow < estadoCaduca))
                {
                    return estadoVisto.Value;
                }
            }
            FilaEstadoTabla fila = db.Database.SqlQuery<FilaEstadoTabla>(SQL_ESTADO).Single();
            EstadoTablaDocumentos estado = EstadosTablaDocumentos.Desde(fila.Tabla, fila.ColumnasBlob, fila.ColumnaContenido);
            lock (candadoEstado)
            {
                estadoVisto = estado;
                estadoCaduca = DateTime.UtcNow + REPETIR_ESTADO;
            }
            return estado;
        }

        public bool ExisteTabla() => Estado() != EstadoTablaDocumentos.SinTabla;

        public static bool ExisteTabla(NVEntities db) => Estado(db) != EstadoTablaDocumentos.SinTabla;

        public bool ExistePedido(string empresa, int pedido)
        {
            using (var db = new NVEntities())
            {
                return db.Database.SqlQuery<bool>(SQL_EXISTE_PEDIDO, Empresa(empresa), Pedido(pedido)).Single();
            }
        }

        // ------------------------------------------------------------------ SQL según el estado (públicos para los tests)

        internal static string Columnas(EstadoTablaDocumentos e) => EstadosTablaDocumentos.ConColumnasNuevas(e) ? COLUMNAS_NUEVAS : COLUMNAS_ORIGINAL;

        internal static string ColumnaContenido(EstadoTablaDocumentos e) =>
            EstadosTablaDocumentos.ConColumnaContenido(e) ? "Contenido" : "CAST(NULL AS varbinary(max)) AS Contenido";

        internal static string SinQuitados(EstadoTablaDocumentos e) => EstadosTablaDocumentos.ConColumnasNuevas(e) ? " AND Borrado = 0" : string.Empty;

        internal static string SqlListar(EstadoTablaDocumentos e) =>
            "SELECT " + Columnas(e) + " FROM dbo.PedidosCompraAdjuntos WHERE Empresa = @empresa AND Pedido = @pedido" + SinQuitados(e) + " ORDER BY Fecha, Id";

        internal static string SqlLeer(EstadoTablaDocumentos e) =>
            "SELECT " + Columnas(e) + ", " + ColumnaContenido(e) + " FROM dbo.PedidosCompraAdjuntos WHERE Id = @id" + SinQuitados(e);

        internal const string SQL_BUSCAR_POR_DOCUMENTO = "SELECT " + COLUMNAS_NUEVAS + " FROM dbo.PedidosCompraAdjuntos " +
            "WHERE Empresa = @empresa AND Proveedor = @proveedor AND (@numero IS NULL OR NumeroDocumentoProv = @numero) AND Borrado = 0 ORDER BY Fecha DESC, Id DESC";

        /// <summary>El pedido donde ya está una factura (por número de factura del proveedor o por la huella del PDF), o null. Con los quitados: la factura sigue registrada.</summary>
        internal static string SqlBuscarFactura(EstadoTablaDocumentos e) =>
            "SELECT TOP 1 " + Columnas(e) + " FROM dbo.PedidosCompraAdjuntos WHERE (@factura IS NOT NULL AND (NumeroFacturaProveedor = @factura" +
            (EstadosTablaDocumentos.ConColumnasNuevas(e) ? " OR NumeroDocumentoProv = @factura" : string.Empty) + ")) OR Huella = @huella ORDER BY Id";

        internal static string SqlInsertar(EstadoTablaDocumentos e)
        {
            const string SALIDA = "OUTPUT INSERTED.Id, RTRIM(INSERTED.Empresa) AS Empresa, CAST(INSERTED.Pedido AS int) AS Pedido, INSERTED.Nombre, INSERTED.TipoContenido, " +
                "INSERTED.Tamano, INSERTED.Huella, INSERTED.Origen, INSERTED.NumeroFacturaProveedor, INSERTED.Usuario, INSERTED.Fecha";
            if (!EstadosTablaDocumentos.ConColumnasNuevas(e))
            {
                return "INSERT INTO dbo.PedidosCompraAdjuntos (Empresa, Pedido, Nombre, TipoContenido, Tamano, Huella, Contenido, Origen, NumeroFacturaProveedor, Usuario) " +
                    SALIDA + ", CAST('" + AmbitosDocumento.DE_LAS_FILAS_SIN_AMBITO + "' AS varchar(30)) AS Ambito, CAST(NULL AS varchar(10)) AS Proveedor, " +
                    "CAST(INSERTED.NumeroFacturaProveedor AS nvarchar(50)) AS NumeroDocumentoProv, CAST(NULL AS varchar(20)) AS Tipo, CAST(NULL AS varchar(10)) AS FacturaCmp, " +
                    "CAST(NULL AS int) AS Asiento, CAST(NULL AS varchar(63)) AS Contenedor, CAST(NULL AS varchar(400)) AS RutaBlob " +
                    "VALUES (@empresa, @pedido, @nombre, @tipo, @tamano, @huella, @contenido, @origen, @factura, @usuario)";
            }
            bool conContenido = EstadosTablaDocumentos.ConColumnaContenido(e);
            // El proveedor, si no viene, el del pedido
            return "INSERT INTO dbo.PedidosCompraAdjuntos (Empresa, Pedido, Nombre, TipoContenido, Tamano, Huella, " + (conContenido ? "Contenido, " : string.Empty) +
                "Origen, NumeroFacturaProveedor, Usuario, Ambito, Proveedor, NumeroDocumentoProv, Tipo, FacturaCmp, Asiento, CorreoMensajeId, Contenedor, RutaBlob) " +
                SALIDA + ", INSERTED.Ambito, RTRIM(INSERTED.Proveedor) AS Proveedor, INSERTED.NumeroDocumentoProv, INSERTED.Tipo, RTRIM(INSERTED.FacturaCmp) AS FacturaCmp, " +
                "INSERTED.Asiento, INSERTED.Contenedor, INSERTED.RutaBlob " +
                "SELECT @empresa, @pedido, @nombre, @tipo, @tamano, @huella, " + (conContenido ? "@contenido, " : string.Empty) +
                "@origen, @factura, @usuario, @ambito, ISNULL(@proveedor, (SELECT TOP 1 RTRIM([NºProveedor]) FROM CabPedidoCmp WHERE Empresa = @empresa AND [Número] = @pedido)), " +
                "@numero, @tipoDocumento, @facturaCmp, @asiento, @correo, @contenedor, @ruta";
        }

        internal const string SQL_QUITAR = @"UPDATE dbo.PedidosCompraAdjuntos
SET Borrado = 1, BorradoPor = @usuario, FechaBorrado = GETDATE(), MotivoBorrado = @motivo
OUTPUT INSERTED.Id, RTRIM(INSERTED.Empresa) AS Empresa, CAST(INSERTED.Pedido AS int) AS Pedido, INSERTED.Nombre, INSERTED.TipoContenido, INSERTED.Tamano,
       INSERTED.Huella, INSERTED.Origen, INSERTED.NumeroFacturaProveedor, INSERTED.Usuario, INSERTED.Fecha, INSERTED.Ambito, RTRIM(INSERTED.Proveedor) AS Proveedor,
       INSERTED.NumeroDocumentoProv, INSERTED.Tipo, RTRIM(INSERTED.FacturaCmp) AS FacturaCmp, INSERTED.Asiento, INSERTED.Contenedor, INSERTED.RutaBlob
WHERE Id = @id AND Borrado = 0";

        internal const string SQL_CONTAR_PENDIENTES = @"SELECT COUNT(*) AS Documentos, CAST(ISNULL(SUM(CAST(DATALENGTH(Contenido) AS bigint)), 0) AS bigint) AS Bytes
FROM dbo.PedidosCompraAdjuntos WHERE Contenido IS NOT NULL AND RutaBlob IS NULL";

        internal const string SQL_LEER_PENDIENTES = "SELECT TOP (@maximo) " + COLUMNAS_NUEVAS + ", Contenido FROM dbo.PedidosCompraAdjuntos " +
            "WHERE Contenido IS NOT NULL AND RutaBlob IS NULL ORDER BY Id";

        internal const string SQL_SIGUE_PENDIENTE = "SELECT COUNT(*) FROM dbo.PedidosCompraAdjuntos WITH (UPDLOCK, HOLDLOCK) " +
            "WHERE Id = @id AND Contenido IS NOT NULL AND RutaBlob IS NULL AND Huella = @huella";

        internal const string SQL_MIGRADO = "UPDATE dbo.PedidosCompraAdjuntos SET Contenedor = @contenedor, RutaBlob = @ruta, Contenido = NULL WHERE Id = @id";

        // ------------------------------------------------------------------ lecturas

        public List<FilaDocumentoProveedor> Listar(string empresa, int pedido)
        {
            using (var db = new NVEntities())
            {
                EstadoTablaDocumentos e = Estado(db);
                return e == EstadoTablaDocumentos.SinTabla ? new List<FilaDocumentoProveedor>()
                    : db.Database.SqlQuery<FilaDocumentoProveedor>(SqlListar(e), Empresa(empresa), Pedido(pedido)).ToList();
            }
        }

        public List<FilaDocumentoProveedor> BuscarPorDocumento(string empresa, string proveedor, string numero)
        {
            using (var db = new NVEntities())
            {
                if (!EstadosTablaDocumentos.ConColumnasNuevas(Estado(db)))
                {
                    return new List<FilaDocumentoProveedor>();
                }
                return db.Database.SqlQuery<FilaDocumentoProveedor>(SQL_BUSCAR_POR_DOCUMENTO, Empresa(empresa),
                    new SqlParameter("@proveedor", SqlDbType.VarChar, 10) { Value = (object)Recortar(proveedor, 10) ?? DBNull.Value },
                    new SqlParameter("@numero", SqlDbType.NVarChar, 50) { Value = (object)Recortar(numero, 50) ?? DBNull.Value }).ToList();
            }
        }

        public AdjuntoPedidoCompraContenido Leer(int id)
        {
            using (var db = new NVEntities())
            {
                EstadoTablaDocumentos e = Estado(db);
                return e == EstadoTablaDocumentos.SinTabla ? null
                    : db.Database.SqlQuery<AdjuntoPedidoCompraContenido>(SqlLeer(e), new SqlParameter("@id", id)).FirstOrDefault();
            }
        }

        // ------------------------------------------------------------------ escrituras

        public FilaDocumentoProveedor Crear(AdjuntoPedidoCompraNuevo adjunto)
        {
            using (var db = new NVEntities())
            {
                return Insertar(db, adjunto);
            }
        }

        /// <summary>
        /// Dentro de la transacción que tenga abierta <paramref name="db"/>. Si el documento trae ruta del blob, la columna Contenido va vacía;
        /// si no, el contenido va a la columna (solo antes del script B: después, lanza).
        /// </summary>
        public static FilaDocumentoProveedor Insertar(NVEntities db, AdjuntoPedidoCompraNuevo a)
        {
            EstadoTablaDocumentos e = Estado(db);
            if (e == EstadoTablaDocumentos.SinTabla)
            {
                throw new InvalidOperationException(PreparadorContenidoDocumento.MENSAJE_SIN_TABLA);
            }
            bool alBlob = !string.IsNullOrWhiteSpace(a.RutaBlob);
            if (alBlob && !EstadosTablaDocumentos.ConColumnasNuevas(e))
            {
                throw new InvalidOperationException("El documento está en el blob pero la tabla aún no tiene sus columnas (Scripts/DocumentosProveedor_Blob.sql).");
            }
            if (!alBlob && !EstadosTablaDocumentos.ConColumnaContenido(e))
            {
                throw new InvalidOperationException("La tabla ya no guarda el contenido: el documento tiene que ir al blob.");
            }
            var parametros = new List<SqlParameter>
            {
                Empresa(a.Empresa),
                new SqlParameter("@pedido", SqlDbType.Int) { Value = (object)a.Pedido ?? DBNull.Value },
                new SqlParameter("@nombre", SqlDbType.NVarChar, 200) { Value = Recortar(a.Nombre, 200) ?? "adjunto" },
                new SqlParameter("@tipo", SqlDbType.VarChar, 100) { Value = Recortar(a.TipoContenido, 100) ?? "application/octet-stream" },
                new SqlParameter("@tamano", SqlDbType.Int) { Value = a.Contenido.Length },
                new SqlParameter("@huella", SqlDbType.Char, 64) { Value = HuellaAdjunto.Calcular(a.Contenido) },
                new SqlParameter("@origen", SqlDbType.VarChar, 20) { Value = Recortar(a.Origen, 20) ?? OrigenesAdjuntoPedidoCompra.MANUAL },
                new SqlParameter("@factura", SqlDbType.NVarChar, 50) { Value = (object)Recortar(a.NumeroFacturaProveedor, 50) ?? DBNull.Value },
                new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = Recortar(a.Usuario, 50) ?? UsuarioAuditoriaHelper.DESCONOCIDO }
            };
            if (EstadosTablaDocumentos.ConColumnaContenido(e))
            {
                parametros.Add(new SqlParameter("@contenido", SqlDbType.VarBinary, -1) { Value = alBlob ? (object)DBNull.Value : a.Contenido });
            }
            if (EstadosTablaDocumentos.ConColumnasNuevas(e))
            {
                parametros.Add(new SqlParameter("@ambito", SqlDbType.VarChar, 30) { Value = Recortar(a.Ambito, AmbitosDocumento.LONGITUD_MAXIMA) ?? AmbitosDocumento.DE_LAS_FILAS_SIN_AMBITO });
                parametros.Add(new SqlParameter("@proveedor", SqlDbType.VarChar, 10) { Value = (object)Recortar(a.Proveedor, 10) ?? DBNull.Value });
                parametros.Add(new SqlParameter("@numero", SqlDbType.NVarChar, 50) { Value = (object)Recortar(a.NumeroDocumentoProv, 50) ?? DBNull.Value });
                parametros.Add(new SqlParameter("@tipoDocumento", SqlDbType.VarChar, 20) { Value = (object)Recortar(a.Tipo, 20) ?? DBNull.Value });
                parametros.Add(new SqlParameter("@facturaCmp", SqlDbType.VarChar, 10) { Value = (object)Recortar(a.FacturaCmp, 10) ?? DBNull.Value });
                parametros.Add(new SqlParameter("@asiento", SqlDbType.Int) { Value = (object)a.Asiento ?? DBNull.Value });
                parametros.Add(new SqlParameter("@correo", SqlDbType.NVarChar, 400) { Value = (object)Recortar(a.CorreoMensajeId, 400) ?? DBNull.Value });
                parametros.Add(new SqlParameter("@contenedor", SqlDbType.VarChar, 63) { Value = alBlob ? (object)Recortar(a.Contenedor, 63) ?? DBNull.Value : DBNull.Value });
                parametros.Add(new SqlParameter("@ruta", SqlDbType.VarChar, 400) { Value = alBlob ? (object)a.RutaBlob.Trim() : DBNull.Value });
            }
            return db.Database.SqlQuery<FilaDocumentoProveedor>(SqlInsertar(e), parametros.Cast<object>().ToArray()).Single();
        }

        /// <summary>Dentro de la transacción que tenga abierta <paramref name="db"/>. Sin la tabla, null.</summary>
        public static FilaDocumentoProveedor BuscarFactura(NVEntities db, string numeroFactura, string huella)
        {
            EstadoTablaDocumentos e = Estado(db);
            if (e == EstadoTablaDocumentos.SinTabla)
            {
                return null;
            }
            return db.Database.SqlQuery<FilaDocumentoProveedor>(SqlBuscarFactura(e),
                new SqlParameter("@factura", SqlDbType.NVarChar, 50) { Value = (object)Recortar(numeroFactura, 50) ?? DBNull.Value },
                new SqlParameter("@huella", SqlDbType.Char, 64) { Value = (object)huella ?? DBNull.Value })
                .FirstOrDefault();
        }

        public FilaDocumentoProveedor Quitar(int id, string usuario, string motivo)
        {
            using (var db = new NVEntities())
            {
                if (!EstadosTablaDocumentos.ConColumnasNuevas(Estado(db)))
                {
                    throw new InvalidOperationException("Sin Scripts/DocumentosProveedor_Blob.sql no se puede quitar un documento (nunca se borra).");
                }
                using (DbContextTransaction transaccion = db.Database.BeginTransaction())
                {
                    FilaDocumentoProveedor quitado = db.Database.SqlQuery<FilaDocumentoProveedor>(SQL_QUITAR,
                        new SqlParameter("@id", id),
                        new SqlParameter("@usuario", SqlDbType.NVarChar, 50) { Value = Recortar(usuario, 50) ?? UsuarioAuditoriaHelper.DESCONOCIDO },
                        new SqlParameter("@motivo", SqlDbType.NVarChar, 300) { Value = Recortar(motivo, 300) ?? "(sin motivo)" }).FirstOrDefault();
                    if (quitado == null)
                    {
                        transaccion.Rollback();
                        return null;
                    }
                    ApuntarModificacion(db, TABLA_MODIFICACIONES,
                        $"Documento {quitado.Id} «{quitado.Nombre}» ({quitado.Tamano} bytes, {quitado.Origen}, ámbito {quitado.Ambito}" +
                        (quitado.Pedido.HasValue ? $", pedido {quitado.Pedido} (empresa {quitado.Empresa})" : $", empresa {quitado.Empresa}") +
                        (string.IsNullOrEmpty(quitado.Proveedor) ? string.Empty : $", proveedor {quitado.Proveedor}") +
                        (string.IsNullOrEmpty(quitado.NumeroDocumentoProv) ? string.Empty : $", documento {quitado.NumeroDocumentoProv}") +
                        $", huella {quitado.Huella}, subido por {quitado.Usuario} el {quitado.Fecha:dd/MM/yyyy HH:mm})",
                        "Quitado (borrado lógico; la fila y el fichero se conservan). Motivo: " + (Recortar(motivo, 300) ?? "(sin motivo)"), usuario);
                    transaccion.Commit();
                    return quitado;
                }
            }
        }

        // ------------------------------------------------------------------ migración de la columna al blob

        public ResumenDocumentosPendientes ContarPendientes()
        {
            using (var db = new NVEntities())
            {
                EstadoTablaDocumentos e = Estado(db);
                return e != EstadoTablaDocumentos.ConBlob ? new ResumenDocumentosPendientes()
                    : db.Database.SqlQuery<ResumenDocumentosPendientes>(SQL_CONTAR_PENDIENTES).Single();
            }
        }

        public List<AdjuntoPedidoCompraContenido> LeerPendientes(int maximo)
        {
            using (var db = new NVEntities())
            {
                return Estado(db) != EstadoTablaDocumentos.ConBlob ? new List<AdjuntoPedidoCompraContenido>()
                    : db.Database.SqlQuery<AdjuntoPedidoCompraContenido>(SQL_LEER_PENDIENTES, new SqlParameter("@maximo", maximo)).ToList();
            }
        }

        public bool RegistrarMigrado(int id, string huella, string contenedor, string ruta)
        {
            using (var db = new NVEntities())
            using (DbContextTransaction transaccion = db.Database.BeginTransaction())
            {
                bool sigue = db.Database.SqlQuery<int>(SQL_SIGUE_PENDIENTE, new SqlParameter("@id", id),
                    new SqlParameter("@huella", SqlDbType.Char, 64) { Value = (object)huella ?? DBNull.Value }).Single() > 0;
                if (!sigue)
                {
                    transaccion.Rollback();
                    return false;
                }
                _ = db.Database.ExecuteSqlCommand(SQL_MIGRADO, new SqlParameter("@id", id),
                    new SqlParameter("@contenedor", SqlDbType.VarChar, 63) { Value = contenedor },
                    new SqlParameter("@ruta", SqlDbType.VarChar, 400) { Value = ruta });
                transaccion.Commit();
                return true;
            }
        }

        // ------------------------------------------------------------------ comunes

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

    /// <summary>Para SqlQuery: el estado de la tabla.</summary>
    public class FilaEstadoTabla
    {
        public bool Tabla { get; set; }
        public bool ColumnasBlob { get; set; }
        public bool ColumnaContenido { get; set; }
    }
}
