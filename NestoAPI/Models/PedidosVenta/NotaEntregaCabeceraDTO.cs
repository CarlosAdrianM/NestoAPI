namespace NestoAPI.Models.PedidosVenta
{
    /// <summary>
    /// NestoAPI#757 (corte 1 de #755): la cabecera de una nota de entrega, de GET api/NotasEntrega/{empresa}/{pedido} y de la
    /// respuesta del PUT …/Cabecera. Sin fila en NotasEntregaCabecera (las de Nesto viejo): Entrega, 1 bulto.
    /// </summary>
    public class NotaEntregaCabeceraDTO
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        /// <summary>"Entrega", "Recogida" o, NestoAPI#786, "Cobro" (<see cref="TiposNotaEntrega"/>).</summary>
        public string Tipo { get; set; }
        /// <summary>Solo tiene sentido en las de Recogida; en las de Entrega los da el packing (Carlos 30/10/26).</summary>
        public short Bultos { get; set; }
        /// <summary>La factura que se devuelve (solo Recogida), opcional.</summary>
        public string FacturaOriginal { get; set; }
        /// <summary>Corte 4: el pedido de abono creado al escanear la recogida.</summary>
        public int? PedidoAbono { get; set; }
        /// <summary>NotasEntrega.Numero de sus líneas, o null si aún no se ha procesado.</summary>
        public int? NumeroNota { get; set; }
        /// <summary>Alguna línea en −2 (nota de entrega procesada).</summary>
        public bool Procesada { get; set; }
        /// <summary>El último envío del pedido (EnviosAgencia.Numero), o null.</summary>
        public int? EnvioId { get; set; }
        /// <summary>"Tramitado", "Incidentado", "Entregado" o null (sin envío o sin tramitar).</summary>
        public string EstadoEnvio { get; set; }
        /// <summary>"NE{pedido}" en las de entrega, "NR{pedido}" en las de recogida, "NC{pedido}" en las de cobro (NestoAPI#786).</summary>
        public string CodigoDocumento { get; set; }
    }

    /// <summary>NestoAPI#757: el cuerpo de PUT api/NotasEntrega/{empresa}/{pedido}/Cabecera.</summary>
    public class ActualizarNotaEntregaCabeceraDTO
    {
        public string Tipo { get; set; }
        /// <summary>Recogida: obligatorio y ≥ 1 (sin él, 1). Entrega: no se valida; se guarda el valor por defecto (1).</summary>
        public short? Bultos { get; set; }
        /// <summary>Solo en Recogida. En Entrega se IGNORA (se guarda NULL), no da error.</summary>
        public string FacturaOriginal { get; set; }
    }

    /// <summary>NestoAPI#758: el cuerpo (opcional) de POST api/NotasEntrega/{empresa}/{pedido}/EtiquetasRecogida.</summary>
    public class EtiquetasRecogidaPeticionDTO
    {
        /// <summary>La impresora de Windows; sin ella, la ImpresoraAgencia del usuario (o la de «(defecto)»).</summary>
        public string Impresora { get; set; }
    }

    /// <summary>NestoAPI#758: la respuesta de POST api/NotasEntrega/{empresa}/{pedido}/EtiquetasRecogida.</summary>
    public class EtiquetasRecogidaResultadoDTO
    {
        /// <summary>Etiquetas mandadas a la impresora (una por bulto de la recogida).</summary>
        public int Impresas { get; set; }
        /// <summary>«NR929554-1», «NR929554-2»…</summary>
        public System.Collections.Generic.List<string> Codigos { get; set; } = new System.Collections.Generic.List<string>();
        /// <summary>La impresora por la que han salido.</summary>
        public string Impresora { get; set; }
    }

    public static class TiposNotaEntrega
    {
        public const string ENTREGA = "Entrega";
        public const string RECOGIDA = "Recogida";
        /// <summary>
        /// NestoAPI#786: nota de solo COBRO (volver a casa del cliente a cobrar). Sin líneas ni bultos: no pasa por picking, packing
        /// ni furgoneta. Se crea con POST api/NotasEntrega/Cobro (no con el POST de pedidos) y entra en el reparto como parada NC{pedido}.
        /// </summary>
        public const string COBRO = "Cobro";
        public const short BULTOS_POR_DEFECTO = 1;
        public const short BULTOS_MAXIMO = 999;

        /// <summary>El tipo bien escrito ("Entrega"/"Recogida"/"Cobro") sin importar mayúsculas ni espacios; null si no es ninguno.</summary>
        public static string Normalizar(string tipo)
        {
            string t = tipo?.Trim();
            if (string.Equals(t, ENTREGA, System.StringComparison.OrdinalIgnoreCase))
            {
                return ENTREGA;
            }
            if (string.Equals(t, RECOGIDA, System.StringComparison.OrdinalIgnoreCase))
            {
                return RECOGIDA;
            }
            if (string.Equals(t, COBRO, System.StringComparison.OrdinalIgnoreCase))
            {
                return COBRO;
            }
            return null;
        }

        /// <summary>
        /// LA regla del tipo de una nota, la del detalle del pedido y la de las listas (NestoAPI#925): null si el pedido no es nota de entrega;
        /// si lo es, el tipo de su fila de NotasEntregaCabecera bien escrito, y sin fila (o con un tipo desconocido), «Entrega».
        /// </summary>
        public static string DeLaNota(bool esNotaEntrega, string tipoFila)
            => esNotaEntrega ? Normalizar(tipoFila) ?? ENTREGA : null;

        /// <summary>«NE{pedido}», «NR{pedido}» o, NestoAPI#786, «NC{pedido}».</summary>
        public static string CodigoDocumento(string tipo, int pedido)
            => tipo == COBRO
                ? Infraestructure.Agencias.RepartoPropio.CodigoNotaEntrega.DocumentoCobro(pedido)
                : Infraestructure.Agencias.RepartoPropio.CodigoNotaEntrega.Documento(tipo == RECOGIDA, pedido);

        /// <summary>NestoAPI#758: «NOTA DE ENTREGA» / «NOTA DE RECOGIDA» (NestoAPI#786: «NOTA DE COBRO»), el título del documento.</summary>
        public static string Titulo(string tipo) => tipo == RECOGIDA ? "NOTA DE RECOGIDA" : tipo == COBRO ? "NOTA DE COBRO" : Constantes.Facturas.TiposDocumento.NOTA_ENTREGA;
    }
}
