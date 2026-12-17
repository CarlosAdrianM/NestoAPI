using NestoAPI.Models.PedidosBase;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Models.PedidosCompra
{
    public class LineaPedidoCompraDTO : LineaPedidoBase
    {
        public LineaPedidoCompraDTO() : base()
        {
            Descuentos = new List<DescuentoCantidadCompra>();
        }
        public int Id { get; set; }
        public int Estado { get; set; }
        public string TipoLinea { get; set; }
        public string Texto { get; set; }
        public DateTime FechaRecepcion { get; set; }
        private int _cantidad;
        public override int Cantidad { 
            get => _cantidad;
            set {
                if (Descuentos != null && Descuentos.Any())
                {
                    // Manda el tramo más alto que alcanza la cantidad, igual que en el DTO de Nesto
                    // (con OrderBy se cogía el más bajo y la línea salía a precio del primer tramo).
                    var descuentoActual = Descuentos.Where(d => d.CantidadMinima <= _cantidad).OrderByDescending(d => d.CantidadMinima).FirstOrDefault();
                    var descuentoNuevo = Descuentos.Where(d => d.CantidadMinima <= value).OrderByDescending(d => d.CantidadMinima).FirstOrDefault();

                    if (descuentoNuevo == null)
                    {
                        descuentoNuevo = new DescuentoCantidadCompra
                        {
                            CantidadMinima = 0,
                            Descuento = 0,
                            Precio = 0
                        };
                    }

                    if (PrecioUnitario != descuentoNuevo.Precio)
                    {
                        PrecioUnitario = descuentoNuevo.Precio;
                    }
                    if (DescuentoProducto != descuentoNuevo.Descuento)
                    {
                        DescuentoProducto = descuentoNuevo.Descuento;
                    }
                }
                _cantidad = value;
            }
        }
        public int CantidadBruta { get; set; }
        public decimal DescuentoProveedor { 
            get => DescuentoEntidad; 
            set => DescuentoEntidad = value; 
        }
        public string CodigoIvaProducto { get; set; }
        /// <summary>
        /// NestoAPI#933 (aditivo): LinPedidoCmp.[% IRPF] en tanto por uno (0,15 = 15 %). El total de la línea lo resta, como en la BD
        /// (base 2.625, IRPF 0,15 → total 2.231,25).
        /// </summary>
        public decimal PorcentajeIrpf { get; set; }
        public decimal ImporteIrpf => BaseImponible * PorcentajeIrpf;
        public override decimal Total => base.Total - ImporteIrpf;
        public int StockMaximo { get; set; }
        public int PendienteEntregar { get; set; }
        public int PendienteRecibir { get; set; }
        public int Stock { get; set; }
        public int Multiplos { get; set; }
        public string Grupo { get; set; }
        public string Subgrupo { get; set; }
        public decimal PrecioTarifa { get; set; }
        public int EstadoProducto { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public string CentroCoste { get; set; }
        public string Departamento { get; set; }
        public bool Enviado { get; set; }



        public override decimal Bruto { get => (decimal)(CantidadCobrada == null ? Cantidad * PrecioUnitario : CantidadCobrada * PrecioUnitario); }

        /// <summary>
        /// NestoAPI#510: el pronto pago forma parte del descuento de la línea de compra, igual que en
        /// venta y exactamente como lo recalcula el trigger trgLinPedidoCmpUpd en la base de datos:
        /// 1 − (1−DProv)(1−DProd)(1−Dto)(1−DPP). La fórmula heredada de LineaPedidoBase no lo incluía,
        /// así que un pedido con PP5 (220319) abierto desde Nesto nuevo enseñaba otras bases.
        /// </summary>
        public override decimal SumaDescuentos => AplicarDescuento
            ? 1 - ((1 - DescuentoEntidad) * (1 - DescuentoProducto) * (1 - DescuentoLinea) * (1 - DescuentoPP))
            : 1 - ((1 - DescuentoLinea) * (1 - DescuentoPP));
        public int? CantidadCobrada { get; set; }
        public int? CantidadRegalo { get; set; }


        public List<DescuentoCantidadCompra> Descuentos { get; set; }
        public List<OfertaCompra> Ofertas { get; set; }
    }
}