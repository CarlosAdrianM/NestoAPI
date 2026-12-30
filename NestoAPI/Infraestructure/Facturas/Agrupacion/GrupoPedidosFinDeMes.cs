using NestoAPI.Models;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>
    /// NestoAPI#727: los pedidos de fin de mes (FDM, sin P.O.) de un cliente con algún albarán hasta la fecha de corte. Se
    /// reúnen en un único pedido y se factura ese pedido. Sugerencia 1522 (30/11/26): por defecto un grupo POR CONTACTO
    /// (<see cref="Contacto"/>); si el cliente junta sus contactos (<see cref="JuntarContactos"/>), todos en uno.
    /// </summary>
    public class GrupoPedidosFinDeMes
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        /// <summary>NestoAPI#792: el IVA de cabecera común a los pedidos del grupo (recortado, en mayúsculas; "" sin IVA).</summary>
        public string IVA { get; set; }
        /// <summary>Sugerencia 1522: el contacto del grupo (recortado) si es una factura por contacto; null si junta los contactos.</summary>
        public string Contacto { get; set; }
        /// <summary>Sugerencia 1522: el cliente junta todos sus contactos en una factura a la ficha principal.</summary>
        public bool JuntarContactos { get; set; }
        public IList<CabPedidoVta> Pedidos { get; set; } = new List<CabPedidoVta>();

        /// <summary>Novedad 1811: el grupo es solo de este pedido «Al completar» sin completar (null en los demás).</summary>
        internal PedidoSinCompletarFinDeMes AlCompletar { get; set; }
        /// <summary>Novedad 1811: con la regla en sombra, qué pasaría con los pedidos sin completar del grupo (null con el interruptor apagado).</summary>
        internal IList<PedidoSinCompletarFinDeMes> SinCompletarConLimite { get; set; }

        /// <summary>
        /// Identifica el grupo entre la vista previa y la ejecución: «empresa|cliente|contacto (o *)|IVA» y, si es de un solo pedido «Al
        /// completar» sin completar (novedad 1811), «|pedido» al final.
        /// </summary>
        public string Clave => $"{Empresa}|{Cliente}|{(JuntarContactos || Contacto == null ? "*" : Contacto)}|{IVA}{(AlCompletar == null ? string.Empty : $"|{AlCompletar.Pedido}")}";
    }
}
