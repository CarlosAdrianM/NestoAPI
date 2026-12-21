namespace NestoAPI.Models.PedidosVenta
{
    public class PrepagoDTO
    {
        public string ConceptoAdicional { get; set; }
        public string CuentaContable { get; set; }        
        public string Factura { get; set; }
        public decimal Importe { get; set; }        
        public int Pedido { get; set; }
        /// <summary>
        /// NestoAPI#860: el día real del cobro (Prepagos.FechaCobro, fuera del EDMX). Opcional: null = como hoy (al
        /// contabilizar, la fecha de la factura) y, al modificar el pedido, no se toca lo guardado. Con hora, solo cuenta el
        /// día. Posterior a hoy → 400.
        /// </summary>
        public System.DateTime? FechaCobro { get; set; }
        /// <summary>
        /// Medida 3 de los prepagos (Carlos 01/12/26): de dónde viene (Prepagos.Origen, fuera del EDMX; ver OrigenesPrepago). Null = a mano.
        /// Al leer el pedido dice si es automático (no se puede cambiar importe, fecha de cobro ni cuenta, ni quitarlo). Al CREAR un prepago
        /// (POST, o uno nuevo en el PUT) solo se admiten los valores conocidos (CanalesExternos de Nesto: «CANAL_EXTERNO»); en uno que ya
        /// existe se ignora: el origen no se cambia nunca.
        /// </summary>
        public string Origen { get; set; }
        /// <summary>
        /// Carlos 21/12/26 (aditivo): el Id del prepago (Prepagos.Id) al leer el pedido, para «Pasar al extracto». Null al crear; el PUT
        /// lo ignora (los prepagos se emparejan por concepto, como siempre).
        /// </summary>
        public int? Id { get; set; }
        /// <summary>
        /// Carlos 21/12/26 (aditivo, solo lectura): el GET del pedido dice si este usuario puede «Pasar al extracto» este prepago
        /// (sin factura, importe ≠ 0 y Administración, Dirección o Informática; <see cref="Infraestructure.Pagos.ReglaPrepagoAlExtracto"/>).
        /// Se ignora al guardar.
        /// </summary>
        public bool PuedePasarAlExtracto { get; set; }
    }
}