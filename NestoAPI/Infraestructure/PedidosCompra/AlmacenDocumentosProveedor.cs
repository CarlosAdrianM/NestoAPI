using NestoAPI.Infraestructure.AlmacenBlob;
using NestoAPI.Infraestructure.PreparacionAlmacen;
using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    /// <summary>
    /// Documentos de proveedor en el blob (Carlos 10/12/26): el contenedor PRIVADO <c>documentos-proveedor</c> de la cuenta de siempre. Lo crea
    /// Carlos a mano; sin él o sin cadena de conexión, las subidas dan 503 y lo que siga en la columna Contenido se sigue descargando.
    /// </summary>
    public interface IAlmacenDocumentosProveedor : IAlmacenBlob
    {
    }

    public class AlmacenDocumentosProveedorAzure : AlmacenBlobAzure, IAlmacenDocumentosProveedor
    {
        public const string CONTENEDOR = "documentos-proveedor";

        public AlmacenDocumentosProveedorAzure() : base(CONTENEDOR)
        {
        }
    }

    /// <summary>
    /// Cómo está la tabla dbo.PedidosCompraAdjuntos: sin ella; como la dejó Scripts/PedidosCompraAdjuntos_FacturasMeta.sql (el PDF en la columna
    /// Contenido); con Scripts/DocumentosProveedor_Blob.sql (columnas del blob, ámbito y borrado lógico; el contenido viejo sigue en la columna
    /// hasta migrarlo); o con Scripts/DocumentosProveedor_QuitarContenido.sql (ya sin la columna Contenido).
    /// </summary>
    public enum EstadoTablaDocumentos
    {
        SinTabla = 0,
        Original = 1,
        ConBlob = 2,
        SinContenido = 3
    }

    public static class EstadosTablaDocumentos
    {
        public static EstadoTablaDocumentos Desde(bool tabla, bool columnasBlob, bool columnaContenido) =>
            !tabla ? EstadoTablaDocumentos.SinTabla
            : !columnasBlob ? EstadoTablaDocumentos.Original
            : columnaContenido ? EstadoTablaDocumentos.ConBlob
            : EstadoTablaDocumentos.SinContenido;

        /// <summary>Con las columnas del script A (ámbito, proveedor, borrado lógico, blob).</summary>
        public static bool ConColumnasNuevas(EstadoTablaDocumentos e) => e == EstadoTablaDocumentos.ConBlob || e == EstadoTablaDocumentos.SinContenido;

        public static bool ConColumnaContenido(EstadoTablaDocumentos e) => e == EstadoTablaDocumentos.Original || e == EstadoTablaDocumentos.ConBlob;
    }

    /// <summary>Pura: dónde va el blob de un documento. Por contenido, sin datos del proveedor: {empresa}/{yyyy}/{huella}.{ext}.</summary>
    public static class ReglaRutaDocumento
    {
        public static string Ruta(string empresa, DateTime fecha, string huella, string tipoContenido, string nombre)
        {
            if (string.IsNullOrWhiteSpace(huella))
            {
                throw new ArgumentException("Falta la huella del documento.", nameof(huella));
            }
            string emp = string.IsNullOrWhiteSpace(empresa) ? "sin-empresa" : empresa.Trim();
            return $"{emp}/{fecha.Year.ToString("0000", CultureInfo.InvariantCulture)}/{huella.Trim().ToLowerInvariant()}.{Extension(tipoContenido, nombre)}";
        }

        public static string Extension(string tipoContenido, string nombre)
        {
            switch ((tipoContenido ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "application/pdf": return "pdf";
                case "image/png": return "png";
                case "image/jpeg":
                case "image/jpg": return "jpg";
                case "image/gif": return "gif";
                case "image/webp": return "webp";
                case "image/bmp": return "bmp";
                case "image/tiff": return "tif";
            }
            string ext = string.IsNullOrWhiteSpace(nombre) ? null : Path.GetExtension(nombre.Trim())?.TrimStart('.').ToLowerInvariant();
            if (!string.IsNullOrEmpty(ext) && ext.Length <= 5 && System.Linq.Enumerable.All(ext, char.IsLetterOrDigit))
            {
                return ext;
            }
            return "bin";
        }
    }

    /// <summary>Lo que hay que grabar del contenido de un documento: o en la columna (antes del script A), o en el blob ya subido.</summary>
    public class ContenidoDocumentoPreparado
    {
        /// <summary>null si se puede grabar; si no, el código (SIN_TABLA, SIN_BLOB) y el mensaje para el 503.</summary>
        public string Codigo { get; set; }
        public string Mensaje { get; set; }
        public bool EnColumna { get; set; }
        public string Contenedor { get; set; }
        public string RutaBlob { get; set; }

        public bool Correcto => Codigo == null;
    }

    /// <summary>
    /// El núcleo común del manual y de Meta: decide dónde va el contenido según el estado de la tabla y, si va al blob, lo SUBE (antes de la
    /// transacción de la BD, que solo lleva los metadatos). Nunca en ensayo: el ensayo no llama aquí.
    /// </summary>
    public static class PreparadorContenidoDocumento
    {
        public const string CODIGO_SIN_TABLA = "SIN_TABLA";
        public const string CODIGO_SIN_BLOB = "SIN_BLOB";

        public const string MENSAJE_SIN_TABLA = "Todavía no existen los adjuntos de los pedidos de compra: hay que lanzar Scripts/PedidosCompraAdjuntos_FacturasMeta.sql.";

        public static string MensajeSinBlob(IAlmacenBlob almacen) =>
            almacen == null || !almacen.Configurado
                ? $"No se pueden guardar documentos: falta la cadena de conexión del almacenamiento ({AlmacenFotosBultosAzure.CLAVE_CONEXION})."
                : $"No se pueden guardar documentos: falta crear el contenedor privado «{almacen.Contenedor}» en la cuenta de almacenamiento.";

        /// <summary>¿Se puede guardar ahora? null si sí; si no, el motivo (sin subir nada).</summary>
        public static async Task<ContenidoDocumentoPreparado> Comprobar(EstadoTablaDocumentos estado, IAlmacenBlob almacen)
        {
            if (estado == EstadoTablaDocumentos.SinTabla)
            {
                return new ContenidoDocumentoPreparado { Codigo = CODIGO_SIN_TABLA, Mensaje = MENSAJE_SIN_TABLA };
            }
            if (estado == EstadoTablaDocumentos.Original)
            {
                // Antes del script A, como siempre: el contenido en la columna
                return new ContenidoDocumentoPreparado { EnColumna = true };
            }
            if (almacen == null || !almacen.Configurado)
            {
                return new ContenidoDocumentoPreparado { Codigo = CODIGO_SIN_BLOB, Mensaje = MensajeSinBlob(almacen) };
            }
            bool existe;
            try
            {
                // AlmacenBlobAzure recuerda el «sí»: solo se pregunta a Azure la primera vez
                existe = await almacen.ExisteContenedor().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return new ContenidoDocumentoPreparado { Codigo = CODIGO_SIN_BLOB, Mensaje = "No se ha podido comprobar el almacenamiento de documentos: " + ex.Message };
            }
            if (!existe)
            {
                return new ContenidoDocumentoPreparado { Codigo = CODIGO_SIN_BLOB, Mensaje = MensajeSinBlob(almacen) };
            }
            return new ContenidoDocumentoPreparado { Contenedor = almacen.Contenedor };
        }

        /// <summary>Comprueba y, si va al blob, sube el contenido a su ruta por contenido. Lanza si la subida falla.</summary>
        public static async Task<ContenidoDocumentoPreparado> Preparar(EstadoTablaDocumentos estado, IAlmacenBlob almacen,
            string empresa, DateTime fecha, byte[] contenido, string tipoContenido, string nombre)
        {
            ContenidoDocumentoPreparado preparado = await Comprobar(estado, almacen).ConfigureAwait(false);
            if (!preparado.Correcto || preparado.EnColumna)
            {
                return preparado;
            }
            string ruta = ReglaRutaDocumento.Ruta(empresa, fecha, HuellaAdjunto.Calcular(contenido), tipoContenido, nombre);
            await almacen.Subir(ruta, contenido, string.IsNullOrWhiteSpace(tipoContenido) ? "application/octet-stream" : tipoContenido).ConfigureAwait(false);
            preparado.RutaBlob = ruta;
            return preparado;
        }
    }
}
