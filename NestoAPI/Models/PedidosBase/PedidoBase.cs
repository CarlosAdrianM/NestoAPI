using NestoAPI.Infraestructure;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Models.PedidosBase
{
    public class PedidoBase<T>
        where T : LineaPedidoBase
    {
        public PedidoBase()
        {
            Lineas = new List<T>();
        }

        // Propiedades
        private decimal _descuentoEntidad;
        public decimal DescuentoEntidad
        {
            get => _descuentoEntidad;
            set
            {
                _descuentoEntidad = value;
                foreach (var l in Lineas)
                {
                    l.DescuentoEntidad = value;
                }
            }
        }
        private decimal _descuentoPP;
        public decimal DescuentoPP
        {
            get => _descuentoPP;
            set
            {
                _descuentoPP = value;
                foreach (var l in Lineas)
                {
                    l.DescuentoPP = value;
                }
            }
        }
        public string Usuario { get; set; }

        // Propiedades Calculadas
        public decimal BaseImponible => RoundingHelper.DosDecimalesRound(Lineas.Sum(l => l.BaseImponible));
        // NestoAPI#933: virtual para que el de compra lo calcule como su factura (IVA redondeado por tipo)
        public virtual decimal Total => RoundingHelper.DosDecimalesRound(Lineas.Sum(l => l.Total));

        // Colecciones
        public virtual ICollection<T> Lineas { get; set; }
        public virtual IEnumerable<ParametrosIvaBase> ParametrosIva { get; set; }
    }
}