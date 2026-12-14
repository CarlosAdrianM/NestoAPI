using System;
using System.Linq;
using System.Linq.Expressions;

namespace NestoAPI.Models.Comisiones.Estetica
{
    public class EtiquetaUnionLaser : EtiquetaComisionVentaBase, IEtiquetaComisionVenta
    {

        private readonly decimal _tipoFijoUnionLaser;
        private readonly IServicioComisionesAnuales _servicioComisiones;

        private IQueryable<vstLinPedidoVtaComisione> consulta;
        private IQueryable<vstLinPedidoVtaComisione> consultaRenting;

        public EtiquetaUnionLaser(IServicioComisionesAnuales servicioComisiones)
        {
            _servicioComisiones = servicioComisiones;
            _tipoFijoUnionLaser = 0.1M;
        }
        public EtiquetaUnionLaser(IServicioComisionesAnuales servicioComisiones, decimal tipoFijoUnionLaser)
        {
            _servicioComisiones = servicioComisiones;
            _tipoFijoUnionLaser = tipoFijoUnionLaser;
        }

        public override string Nombre => "Unión Láser";

        public override decimal Comision
        {
            get => Math.Round(Venta * Tipo, 2);
            set => throw new Exception("La comisión de Unión Láser no se puede fijar manualmente");
        }
        public override bool EsComisionAcumulada => false;
        public override bool SumaEnTotalVenta => true;

        public override decimal LeerVentaMes(string vendedor, int anno, int mes, bool incluirAlbaranes)
        {
            return LeerVentaMes(vendedor, anno, mes, incluirAlbaranes, false);
        }
        public override decimal LeerVentaMes(string vendedor, int anno, int mes, bool incluirAlbaranes, bool incluirPicking)
        {
            DateTime fechaDesde = VendedorComisionAnual.FechaDesde(anno, mes);
            DateTime fechaHasta = VendedorComisionAnual.FechaHasta(anno, mes);

            CrearConsultaRenting(vendedor, incluirAlbaranes, fechaDesde, fechaHasta);
            // Carlos 14/12/26: el abono de una factura de renting RESTA (antes sumaba: la Hidra 7 de DV, facturada, abonada
            // y vuelta a facturar en feb-mar de 2026, comisionó tres veces). Se traen las pocas líneas y decide la regla pura.
            decimal ventaRenting = consultaRenting
                .Select(l => new { l.PrecioTarifa, l.Cantidad })
                .ToList()
                .Sum(l => VentaRentingDeLaLinea(l.PrecioTarifa, l.Cantidad));

            CrearConsulta(vendedor, fechaDesde);
            decimal venta = _servicioComisiones.CalcularVentaFiltrada(incluirAlbaranes, fechaDesde, fechaHasta, ref consulta, incluirPicking);

            return venta + ventaRenting;

        }

        public override IQueryable<vstLinPedidoVtaComisione> LeerVentaMesDetalle(string vendedor, int anno, int mes, bool incluirAlbaranes, string etiqueta, bool incluirPicking)
        {
            DateTime fechaDesde = VendedorComisionAnual.FechaDesde(anno, mes);
            DateTime fechaHasta = VendedorComisionAnual.FechaHasta(anno, mes);

            if (consultaRenting == null)
            {
                CrearConsultaRenting(vendedor, incluirAlbaranes, fechaDesde, fechaHasta);
            }

            if (consulta == null)
            {
                CrearConsulta(vendedor, fechaDesde);
            }

            return _servicioComisiones.ConsultaVentaFiltrada(incluirAlbaranes, fechaDesde, fechaHasta, ref consulta, incluirPicking);
        }

        internal const decimal PORCENTAJE_BASE_IMPONIBLE_RENTING = .75M;

        /// <summary>
        /// Lo que una línea de una factura de renting aporta a la venta de Unión Láser: el 75 % de su precio de tarifa
        /// (no su base imponible), en negativo si la línea es un abono (cantidad negativa). Sin tarifa, nada.
        /// La cantidad solo da el signo: no multiplica (igual que antes de este cambio).
        /// </summary>
        internal static decimal VentaRentingDeLaLinea(decimal? precioTarifa, short? cantidad)
        {
            decimal venta = (precioTarifa ?? 0M) * PORCENTAJE_BASE_IMPONIBLE_RENTING;
            return cantidad < 0 ? -venta : venta;
        }

        private Expression<Func<vstLinPedidoVtaComisione, bool>> PredicadoFiltro()
        {
            return l => l.Familia.ToLower() == "unionlaser" &&
                        l.Grupo.ToLower() != "otros aparatos";
        }
        private void CrearConsulta(string vendedor, DateTime fecha)
        {
            var listaVendedores = _servicioComisiones.ListaVendedores(vendedor);

            consulta = _servicioComisiones.Db.vstLinPedidoVtaComisiones
                .Where(l => listaVendedores.Contains(l.Vendedor))
                .Where(PredicadoFiltro())
                .Except(consultaRenting);
        }

        public override bool PerteneceALaEtiqueta(vstLinPedidoVtaComisione linea)
        {
            var filtro = PredicadoFiltro().Compile();
            return filtro(linea);
        }

        private void CrearConsultaRenting(string vendedor, bool incluirAlbaranes, DateTime fechaDesde, DateTime fechaHasta)
        {
            var facturasRenting = _servicioComisiones.Db.RentingFacturas.Select(r => r.Numero);
            var listaVendedores = _servicioComisiones.ListaVendedores(vendedor);

            consultaRenting = _servicioComisiones.Db.vstLinPedidoVtaComisiones.Where(l => listaVendedores.Contains(l.Vendedor) && facturasRenting.Contains(l.Nº_Factura));

            consultaRenting = incluirAlbaranes
                ? consultaRenting.Where(l => l.Estado == 2 || (l.Fecha_Factura >= fechaDesde && l.Fecha_Factura <= fechaHasta && l.Estado == 4))
                : consultaRenting.Where(l => l.Fecha_Factura >= fechaDesde && l.Fecha_Factura <= fechaHasta && l.Estado == 4);
        }

        public override decimal SetTipo(TramoComision tramo)
        {
            return _tipoFijoUnionLaser + tramo.TipoExtra;
        }

        public override object Clone()
        {
            return new EtiquetaUnionLaser(_servicioComisiones, _tipoFijoUnionLaser)
            {
                Venta = Venta,
                Tipo = Tipo
            };
        }
    }
}