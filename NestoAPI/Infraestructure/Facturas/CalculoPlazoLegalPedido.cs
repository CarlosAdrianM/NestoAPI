using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas
{
    /// <summary>
    /// Carlos 01/12/26: el NÚCLEO COMÚN del plazo legal de pago (Ley 3/2004, 60 días desde la entrega) de la factura que saldría de
    /// un pedido: lo usan el fin de mes (con sus lecturas agrupadas), «Crear factura» de un pedido suelto, Facturar rutas y
    /// «Facturar lo servido». Las líneas que entran (con su albarán y su fecha) + los vencimientos previstos
    /// (<see cref="CalculadoraVencimientosPrevistos"/>, con la forma y los plazos de pago del pedido y la fecha de hoy) → <see cref="ReglaPlazoLegalPago.Evaluar"/>. Puro.
    /// </summary>
    public static class CalculoPlazoLegalPedido
    {
        /// <param name="empresa">La empresa de la factura.</param>
        /// <param name="cliente">El cliente (para los días de pago y el texto).</param>
        /// <param name="pedido">El pedido que se factura (forma y plazos de pago, primer vencimiento, contacto de cobro).</param>
        /// <param name="lineasQueEntran">Las líneas que van en la factura.</param>
        /// <param name="datos">Plazos de pago, días de pago y efectos a mano (null = no se pueden calcular los vencimientos).</param>
        /// <param name="hoy">La fecha de la factura (CrearFactura pasa DateTime.Today al procedimiento).</param>
        /// <param name="contactoCobroFicha">Clientes.ContactoCobro del cliente y contacto del pedido (con él ajusta el primer vencimiento
        /// prdCalcularFechaPrimerVto); null = el del pedido.</param>
        public static PlazoLegalPago Calcular(string empresa, string cliente, CabPedidoVta pedido, IEnumerable<LinPedidoVta> lineasQueEntran,
            DatosPlazoLegalFinDeMes datos, DateTime hoy, string contactoCobroFicha = null)
        {
            List<LinPedidoVta> lineas = (lineasQueEntran ?? Enumerable.Empty<LinPedidoVta>()).Where(l => l != null).ToList();
            List<AlbaranEntregado> albaranes = lineas
                .Where(l => l.Fecha_Albarán.HasValue)
                .Select(l => new AlbaranEntregado { Albaran = l.Nº_Albarán, Fecha = l.Fecha_Albarán.Value })
                .ToList();
            DateTime fecha = hoy.Date;
            List<DateTime> vencimientos = null;
            if (datos != null && pedido != null)
            {
                string contactoCobro = string.IsNullOrWhiteSpace(pedido.ContactoCobro) ? pedido.Contacto : pedido.ContactoCobro;
                _ = datos.Plazos.TryGetValue((pedido.PlazosPago ?? string.Empty).Trim(), out DatosPlazosPago plazos);
                _ = datos.DiasPago.TryGetValue(DatosPlazoLegalFinDeMes.ClaveDiasPago(cliente, contactoCobro), out List<int> diasPago);
                // La ficha sin contacto de cobro: el procedimiento busca días de pago del contacto vacío, no encuentra y no ajusta.
                List<int> diasPagoFicha = null;
                if (contactoCobroFicha != null)
                {
                    diasPagoFicha = !string.IsNullOrWhiteSpace(contactoCobroFicha)
                        && datos.DiasPago.TryGetValue(DatosPlazoLegalFinDeMes.ClaveDiasPago(cliente, contactoCobroFicha), out List<int> d)
                        ? d
                        : new List<int>();
                }
                _ = datos.Efectos.TryGetValue(pedido.Número, out List<EfectoPrevisto> efectos);
                vencimientos = CalculadoraVencimientosPrevistos.Calcular(empresa, fecha, plazos, pedido.FijarPrimerVto,
                    pedido.Primer_Vencimiento, diasPago, lineas.Sum(l => l.Total), efectos, diasPagoFicha);
            }
            return ReglaPlazoLegalPago.Evaluar(cliente, pedido?.Contacto, albaranes, vencimientos, fecha, pedido?.PlazosPago, pedido?.Forma_Pago);
        }

        /// <summary>
        /// Las líneas que entrarían HOY en la factura de un pedido suelto: las que están en albarán (estado 2), como prdCrearFacturaVta.
        /// </summary>
        public static List<LinPedidoVta> LineasEnAlbaran(IEnumerable<LinPedidoVta> lineas)
            => (lineas ?? Enumerable.Empty<LinPedidoVta>()).Where(l => l != null && l.Estado == Constantes.EstadosLineaVenta.ALBARAN).ToList();

        /// <summary>
        /// El plazo legal de la factura de un pedido suelto: lee lo que hace falta (<see cref="ILectorPlazoLegalPedido"/>) y calcula.
        /// Nunca lanza: si falla la lectura, ELMAH y «no calculable» (no bloquea). Null si no hay nada que facturar o es un abono
        /// (total de lo que entra ≤ 0: el plazo legal es de lo que nos pagan).
        /// </summary>
        public static PlazoLegalPago CalcularParaPedido(ILectorPlazoLegalPedido lector, string empresa, CabPedidoVta pedido,
            IEnumerable<LinPedidoVta> lineasQueEntran, DateTime hoy)
        {
            List<LinPedidoVta> lineas = (lineasQueEntran ?? Enumerable.Empty<LinPedidoVta>()).Where(l => l != null).ToList();
            if (pedido == null || !lineas.Any() || lineas.Sum(l => l.Total) <= 0)
            {
                return null;
            }
            string cliente = pedido.Nº_Cliente?.Trim();
            try
            {
                DatosPlazoLegalPedido datos = lector.Leer(empresa, cliente, pedido.Contacto?.Trim(), pedido.Número);
                return Calcular(empresa, cliente, pedido, lineas, datos?.Datos, hoy, datos?.ContactoCobroFicha);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Plazo legal de pago] No se ha podido calcular el plazo legal del pedido {pedido.Número}: {ex.Message}. No se comprueba.", ex));
                return Calcular(empresa, cliente, pedido, lineas, null, hoy);
            }
        }
    }

    /// <summary>Carlos 01/12/26: lo que hace falta leer para los vencimientos previstos de UN pedido.</summary>
    public class DatosPlazoLegalPedido
    {
        public DatosPlazoLegalFinDeMes Datos { get; set; }
        /// <summary>Clientes.ContactoCobro del cliente y contacto del pedido (null si no se encuentra la ficha; "" si no tiene).</summary>
        public string ContactoCobroFicha { get; set; }
    }

    public interface ILectorPlazoLegalPedido
    {
        DatosPlazoLegalPedido Leer(string empresa, string cliente, string contacto, int pedido);
    }

    /// <summary>Las mismas lecturas que el fin de mes (<see cref="LectorPlazoLegalFinDeMesEf"/>) para un pedido, más el contacto de cobro de la ficha.</summary>
    public class LectorPlazoLegalPedidoEf : ILectorPlazoLegalPedido
    {
        private readonly NVEntities db;

        public LectorPlazoLegalPedidoEf(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public DatosPlazoLegalPedido Leer(string empresa, string cliente, string contacto, int pedido)
        {
            string emp = (empresa ?? string.Empty).Trim();
            string cli = (cliente ?? string.Empty).Trim();
            string con = (contacto ?? string.Empty).Trim();
            DatosPlazoLegalFinDeMes datos = new LectorPlazoLegalFinDeMesEf(db).Leer(emp, new List<string> { cli }, new List<int> { pedido });
            // Sin ficha: null (se usan los días del contacto de cobro del pedido). Con ficha y sin contacto de cobro: "" (no se ajusta).
            var ficha = db.Clientes.AsNoTracking()
                .Where(c => c.Empresa == emp && c.Nº_Cliente == cli && c.Contacto == con)
                .Select(c => new { c.ContactoCobro })
                .ToList()
                .FirstOrDefault();
            return new DatosPlazoLegalPedido { Datos = datos, ContactoCobroFicha = ficha == null ? null : (ficha.ContactoCobro ?? string.Empty).Trim() };
        }
    }
}
