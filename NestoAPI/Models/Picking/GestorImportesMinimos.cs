using System.Linq;

namespace NestoAPI.Models.Picking
{
    public class GestorImportesMinimos
    {
        public const decimal IMPORTE_MINIMO = 75;
        public const decimal IMPORTE_MINIMO_PENINSULAR = 100;
        public const decimal IMPORTE_MINIMO_BALEARES = 150;
        public const decimal IMPORTE_MINIMO_CANARIAS = 400;
        public const decimal IMPORTE_MINIMO_URGENTE = 100;
        public const decimal IMPORTE_SIN_PORTES = 150;
        public const decimal IMPORTE_MINIMO_ESPEJO = 150;
        public const decimal IMPORTE_MINIMO_TIENDA_ONLINE = 60;
        public const decimal IMPORTE_MINIMO_TIENDA_ONLINE_PRECIO_PUBLICO_FINAL = 10;

        private decimal importeMinimo;

        private PedidoPicking pedido;
        public GestorImportesMinimos(PedidoPicking pedido)
        {
            this.pedido = pedido;
            if (GestorImportesMinimos.esRutaConPortes(pedido.Ruta))
            {
                if (string.IsNullOrEmpty(pedido.Iva))
                {
                    importeMinimo = IMPORTE_MINIMO_ESPEJO;
                }
                else if (pedido.EsPrecioPublicoFinal)
                {
                    this.importeMinimo = IMPORTE_MINIMO_TIENDA_ONLINE_PRECIO_PUBLICO_FINAL;
                } else
                {
                    this.importeMinimo = pedido.EsTiendaOnline ? IMPORTE_MINIMO_TIENDA_ONLINE : IMPORTE_MINIMO;
                }                
            } else
            {
                this.importeMinimo = 0;
            }
        }

        public bool LosProductosSobrePedidoLleganAlImporteMinimo()
        {
            if (pedido.EsNotaEntrega)
            {
                return true; // quitamos notas de entrega
            }

            
            return LineasQueCuentan().Where(l => l.EsSobrePedido && (l.Cantidad != 0 || l.CantidadRecogida != 0)).Sum(BaseQueSeFactura) >= importeMinimo;

        }

        /// <summary>
        /// NestoAPI#542: lo que se le va a cobrar al cliente por esta línea en este albarán. Normalmente lo que
        /// sale (prorrateo por lo reservado); en «todo ahora» se factura la línea entera, incluidas las unidades
        /// a recoger, así que el mínimo de portes se mira sobre la base completa (Carlos, 25/09/26).
        /// </summary>
        private decimal BaseQueSeFactura(LineaPedidoPicking linea)
        {
            if (pedido.FacturaTodoAhora && linea.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
            {
                return linea.BaseImponible;
            }
            return linea.BaseImponibleEntrega;
        }

        public bool LosProductosDelPedidoOriginalLlegabanAlImporteSinPortes()
        {
            return pedido.ImporteOriginalTotal >= IMPORTE_SIN_PORTES;
        }

        public bool LosProductosNoSobrePedidoOriginalesLlegabanAlImporteMinimo()
        {
            return pedido.ImporteOriginalNoSobrePedido >= importeMinimo ||
                pedido.Lineas.All(l => l.TipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE && l.CantidadReservada < 0);
        }

        public static bool esRutaConPortes(string ruta)
        {
            return (ruta == null || ruta.Trim() == "FW" || ruta.Trim() == "00" || ruta.Trim() == "16" || ruta.Trim() == "AT" || ruta.Trim() == "OT");
        }

        /// <summary>Sugerencia 1340: lo que se factura de este pedido en esta pasada (para sumarlo al grupo que viaja junto).</summary>
        public decimal ImporteEntrega() => LineasQueCuentan().Sum(BaseQueSeFactura);

        /// <summary>
        /// Incidencia 1537 (pedido 931694, Carlos 01/12/26): las líneas de esta pasada que cuentan para el mínimo de portes, con LA
        /// regla de siempre (<see cref="Infraestructure.PedidosVenta.ReglaBasePortes"/>): ni el cupón (salvo uno que reduzca la base)
        /// ni el cheque regalo ni las cuentas de portes y reembolso. Antes el cupón que salía con la entrega la bajaba (101,39 € de
        /// productos con un cupón de −82,64 → 18,75 € y portes que el guardado no había puesto).
        /// </summary>
        private System.Collections.Generic.IEnumerable<LineaPedidoPicking> LineasQueCuentan()
        {
            bool cuponReduce = pedido.Cupon?.ReduceBasePortes ?? false;
            string productoCupon = Infraestructure.Cupones.ReglasCupon.ProductoCupon;
            return (pedido.Lineas ?? new System.Collections.Generic.List<LineaPedidoPicking>())
                .Where(l => Infraestructure.PedidosVenta.ReglaBasePortes.Cuenta(l, cuponReduce, productoCupon));
        }

        public bool LaEntregaLlegaAlImporteMinimo()
        {
            // Sugerencia 1340: en modo 6 el mínimo se mira sobre todo lo que viaja junto (decisión 7)
            decimal importeEntrega = ImporteEntrega() + pedido.ImporteEntregaJunto;
            if (importeEntrega >= importeMinimo) {
                return true;
            }
            
            return false;
        }
    }
}