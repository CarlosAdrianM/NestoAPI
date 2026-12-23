using NestoAPI.Infraestructure.AlmacenBlob;
using System;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    /// <summary>Cómo ha ido guardar un documento: la fila grabada, o el código y el mensaje de por qué no se puede guardar ahora (503).</summary>
    public class DocumentoGuardado
    {
        public string Codigo { get; set; }
        public string Mensaje { get; set; }
        public FilaDocumentoProveedor Fila { get; set; }

        public bool Correcto => Codigo == null;
    }

    /// <summary>
    /// EL núcleo de guardar un documento de proveedor (Carlos 23/12/26, corte 3): el mismo para lo que se sube a mano
    /// (<see cref="ServicioDocumentosProveedor.Subir"/>) y para las facturas del correo. Primero el contenido al blob
    /// (<see cref="PreparadorContenidoDocumento"/>) y DESPUÉS la fila, que solo lleva los metadatos. Si grabar la fila falla, la excepción
    /// sale tal cual: el blob se queda sin fila y no estorba (la ruta es por contenido: al repetir se sube al mismo sitio).
    /// </summary>
    public static class NucleoGuardarDocumento
    {
        /// <param name="documento">Con su Contenido y sus metadatos; Contenedor y RutaBlob los pone el núcleo.</param>
        /// <param name="grabar">Graba la fila (cada camino, a su manera: con o sin comprobar que no esté ya).</param>
        public static async Task<DocumentoGuardado> Guardar(EstadoTablaDocumentos estado, IAlmacenBlob almacen, DateTime momento,
            AdjuntoPedidoCompraNuevo documento, Func<AdjuntoPedidoCompraNuevo, FilaDocumentoProveedor> grabar)
        {
            ContenidoDocumentoPreparado preparado = await PreparadorContenidoDocumento.Preparar(estado, almacen, documento.Empresa, momento,
                documento.Contenido, documento.TipoContenido, documento.Nombre).ConfigureAwait(false);
            if (!preparado.Correcto)
            {
                return new DocumentoGuardado { Codigo = preparado.Codigo, Mensaje = preparado.Mensaje };
            }
            documento.Contenedor = preparado.EnColumna ? null : preparado.Contenedor;
            documento.RutaBlob = preparado.EnColumna ? null : preparado.RutaBlob;
            return new DocumentoGuardado { Fila = grabar(documento) };
        }
    }
}
