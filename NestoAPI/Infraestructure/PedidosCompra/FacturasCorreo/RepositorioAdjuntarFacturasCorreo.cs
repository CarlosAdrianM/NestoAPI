using NestoAPI.Infraestructure.PedidosCompra.FacturasMeta;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo
{
    public interface IRepositorioAdjuntarFacturasCorreo
    {
        /// <summary>El estado de dbo.PedidosCompraAdjuntos (con caché).</summary>
        EstadoTablaDocumentos Estado();
        /// <summary>Una fila de la sombra. Null si no existe.</summary>
        FilaFacturaCorreoSombra LeerFila(int id);
        /// <summary>
        /// Los documentos que pueden ser los de esas filas: por la huella, por el correo o por el proveedor. También los quitados. La regla
        /// decide cuál es cuál. La fila de la sombra NO guarda si se adjuntó: se sabe por aquí, que es la única verdad.
        /// </summary>
        List<DocumentoYaGuardado> LeerGuardados(IReadOnlyCollection<FilaFacturaCorreoSombra> filas);
        /// <summary>Los pedidos de las líneas de una factura de compra registrada, sin repetir (como mucho dos: basta para saber si es uno solo).</summary>
        List<int> LeerPedidosDeFactura(string empresa, string proveedor, string factura);
        /// <summary>
        /// En una transacción y con sp_getapplock por la huella: si el mismo PDF (huella, o correo + nombre; también quitado) ya está, no graba
        /// nada y devuelve el que hay; si no, lo graba.
        /// </summary>
        (FilaDocumentoProveedor Fila, bool Creada) CrearSiNoEsta(AdjuntoPedidoCompraNuevo documento);
    }

    /// <summary>SQL del corte 3. Lee la sombra y dbo.PedidosCompraAdjuntos; solo escribe en esta última, por el INSERT de siempre.</summary>
    public class RepositorioAdjuntarFacturasCorreoSql : IRepositorioAdjuntarFacturasCorreo
    {
        private const int MAXIMO_POR_CONSULTA = 200;

        internal const string SQL_FILA = "SELECT " + RepositorioFacturasCorreoSombraSql.COLUMNAS + " FROM dbo.ComprasFacturasCorreoSombra WITH (NOLOCK) WHERE Id = @id";

        /// <summary>{0} = condiciones unidas con OR. Con los quitados (Borrado): la regla no los vuelve a guardar.</summary>
        internal const string SQL_GUARDADOS = @"
SELECT Id, RTRIM(Empresa) AS Empresa, CAST(Pedido AS int) AS Pedido, RTRIM(Proveedor) AS Proveedor, NumeroDocumentoProv, Tipo, Nombre, RTRIM(Huella) AS Huella,
       CorreoMensajeId, Origen, Usuario, Fecha, Borrado
FROM dbo.PedidosCompraAdjuntos WITH (NOLOCK)
WHERE {0}";

        internal const string SQL_EL_MISMO = "SELECT TOP 1 " + RepositorioAdjuntosPedidosCompraSql.COLUMNAS_NUEVAS + " FROM dbo.PedidosCompraAdjuntos " +
            "WHERE Huella = @huella OR (CorreoMensajeId = @correo AND Nombre = @nombre) ORDER BY Borrado, Id";

        /// <summary>El mismo acceso que las facturas anteriores del proveedor (LectorFacturasAnteriores): Empresa, NºProveedor y NºFactura.</summary>
        internal const string SQL_PEDIDOS_DE_FACTURA = "SELECT DISTINCT TOP (2) l.[Número] FROM dbo.LinPedidoCmp l WITH (NOLOCK) " +
            "WHERE l.Empresa = @empresa AND l.[NºProveedor] = @proveedor AND l.[NºFactura] = @factura";

        public EstadoTablaDocumentos Estado() => new RepositorioAdjuntosPedidosCompraSql().Estado();

        public FilaFacturaCorreoSombra LeerFila(int id)
        {
            using (var db = new NVEntities())
            {
                return db.Database.SqlQuery<FilaFacturaCorreoSombra>(SQL_FILA, new SqlParameter("@id", id)).FirstOrDefault();
            }
        }

        public List<DocumentoYaGuardado> LeerGuardados(IReadOnlyCollection<FilaFacturaCorreoSombra> filas)
        {
            var encontrados = new Dictionary<int, DocumentoYaGuardado>();
            if (filas == null || filas.Count == 0 || !EstadosTablaDocumentos.ConColumnasNuevas(Estado()))
            {
                return new List<DocumentoYaGuardado>();
            }
            using (var db = new NVEntities())
            {
                Buscar(db, "Huella", SqlDbType.Char, 64, filas.Select(f => f.Huella), encontrados);
                Buscar(db, "CorreoMensajeId", SqlDbType.NVarChar, 400, filas.Select(f => f.MensajeId), encontrados);
                Buscar(db, "Proveedor", SqlDbType.VarChar, 10, filas.Select(f => f.Proveedor), encontrados);
            }
            return encontrados.Values.ToList();
        }

        public List<int> LeerPedidosDeFactura(string empresa, string proveedor, string factura)
        {
            using (var db = new NVEntities())
            {
                return db.Database.SqlQuery<int>(SQL_PEDIDOS_DE_FACTURA,
                    new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa.Trim() },
                    new SqlParameter("@proveedor", SqlDbType.Char, 10) { Value = proveedor.Trim() },
                    new SqlParameter("@factura", SqlDbType.Char, 10) { Value = factura.Trim() }).ToList();
            }
        }

        private static void Buscar(NVEntities db, string columna, SqlDbType tipo, int longitud, IEnumerable<string> valores, Dictionary<int, DocumentoYaGuardado> encontrados)
        {
            List<string> distintos = valores.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            for (int i = 0; i < distintos.Count; i += MAXIMO_POR_CONSULTA)
            {
                SqlParameter[] parametros = distintos.Skip(i).Take(MAXIMO_POR_CONSULTA)
                    .Select((v, n) => new SqlParameter("@v" + n, tipo, longitud) { Value = v }).ToArray();
                string condicion = columna + " IN (" + string.Join(", ", parametros.Select(p => p.ParameterName)) + ")";
                foreach (DocumentoYaGuardado d in db.Database.SqlQuery<DocumentoYaGuardado>(string.Format(SQL_GUARDADOS, condicion), parametros).ToList())
                {
                    encontrados[d.Id] = d;
                }
            }
        }

        public (FilaDocumentoProveedor Fila, bool Creada) CrearSiNoEsta(AdjuntoPedidoCompraNuevo documento)
        {
            string huella = HuellaAdjunto.Calcular(documento.Contenido);
            using (var db = new NVEntities())
            {
                return UnidadDeTrabajo.TodoONada(db, $"Guardar la factura {documento.NumeroDocumentoProv} del proveedor {documento.Proveedor} (correo de Compras)", _ =>
                {
                    // El job y una persona a la vez con el mismo PDF: uno espera al otro y encuentra el suyo
                    int bloqueo = db.Database.SqlQuery<int>(RepositorioFacturasMetaSql.SQL_BLOQUEO,
                        new SqlParameter("@recurso", SqlDbType.NVarChar, 255) { Value = "DocumentoProveedor:" + huella }).Single();
                    if (bloqueo < 0)
                    {
                        throw new TimeoutException("Otra persona está guardando el mismo documento.");
                    }
                    FilaDocumentoProveedor ya = db.Database.SqlQuery<FilaDocumentoProveedor>(SQL_EL_MISMO,
                        new SqlParameter("@huella", SqlDbType.Char, 64) { Value = huella },
                        new SqlParameter("@correo", SqlDbType.NVarChar, 400) { Value = (object)documento.CorreoMensajeId ?? DBNull.Value },
                        new SqlParameter("@nombre", SqlDbType.NVarChar, 200) { Value = documento.Nombre }).FirstOrDefault();
                    return ya != null ? (ya, false) : (RepositorioAdjuntosPedidosCompraSql.Insertar(db, documento), true);
                });
            }
        }
    }
}
