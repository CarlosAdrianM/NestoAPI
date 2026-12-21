using System;
using System.Collections.Generic;
using System.Linq;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Models;

namespace NestoAPI.Infraestructure.Agencias
{
    /// <summary>Qué ha decidido <see cref="ReglaFacturaPedidoReembolso"/>.</summary>
    public enum DecisionFacturaReembolso
    {
        /// <summary>El pedido no tiene factura pendiente (o no tiene pedido, o es una devolución): la elección de siempre.</summary>
        SinFacturaPendiente,
        /// <summary>Se liquida la factura del pedido, en la empresa del envío.</summary>
        FacturaDelPedido,
        /// <summary>
        /// La factura pendiente del pedido está en OTRA empresa de la deuda (la 3, con el envío en la 1): no se liquida entre empresas
        /// (la cuenta de reembolsos de la agencia y su pago van en la empresa del envío); la elección de siempre y aviso a ELMAH.
        /// </summary>
        FacturaEnOtraEmpresa
    }

    public class EleccionFacturaReembolso
    {
        public DecisionFacturaReembolso Decision { get; set; }
        /// <summary>El movimiento a liquidar; solo con <see cref="DecisionFacturaReembolso.FacturaDelPedido"/>.</summary>
        public ExtractoCliente Movimiento { get; set; }
        /// <summary>Con <see cref="DecisionFacturaReembolso.FacturaEnOtraEmpresa"/>: la empresa y el documento de la factura.</summary>
        public string EmpresaFactura { get; set; }
        public string DocumentoFactura { get; set; }
    }

    /// <summary>
    /// Novedad 1747 (Carlos 21/12/26; cliente 31517, pedido 933261, factura NV2620252): el reembolso que cobra una agencia de fuera
    /// liquida PRIMERO la factura de su propio pedido, en las empresas de la deuda (la 1 y la 3), con el mismo núcleo que el reparto
    /// propio (<see cref="EmpresaDelCobroReparto.PendientesDeLasFacturas"/>, #801/#807). Pura:
    /// <list type="number">
    /// <item>Solo reembolsos positivos de un envío con pedido; las devoluciones (negativos) siguen como siempre.</item>
    /// <item>Pendientes de las facturas del pedido con pendiente positivo, en estado normal y sin cursos (el mismo filtro que la
    /// elección de siempre). Ninguno = <see cref="DecisionFacturaReembolso.SinFacturaPendiente"/> (también la factura ya liquidada).</item>
    /// <item>Los de la empresa del envío: el que cuadra con el reembolso y, si no, el de mayor pendiente (el más reciente si empatan);
    /// parcial o de más se liquida igual que liquidaba la elección de siempre con un solo movimiento.</item>
    /// <item>Solo en otra empresa: <see cref="DecisionFacturaReembolso.FacturaEnOtraEmpresa"/>, sin movimiento.</item>
    /// </list>
    /// </summary>
    public static class ReglaFacturaPedidoReembolso
    {
        public static EleccionFacturaReembolso Elegir(EnviosAgencia envio, IEnumerable<FacturaPedidoReparto> facturasPedido,
            IEnumerable<ExtractoCliente> pendientesCliente)
        {
            var sinFactura = new EleccionFacturaReembolso { Decision = DecisionFacturaReembolso.SinFacturaPendiente };
            if (envio == null || !envio.Pedido.HasValue || envio.Reembolso <= 0)
            {
                return sinFactura;
            }

            List<ExtractoCliente> candidatos = EmpresaDelCobroReparto.PendientesDeLasFacturas(
                    EmpresaDelCobroReparto.FacturasDelPedido(envio, facturasPedido),
                    EmpresaDelCobroReparto.PendientesDelCliente(envio, pendientesCliente))
                .Where(e => e.ImportePdte > 0 && EmpresaDelCobroReparto.EsPendienteNormal(e))
                .ToList();
            if (candidatos.Count == 0)
            {
                return sinFactura;
            }

            string empresaEnvio = envio.Empresa?.Trim();
            List<ExtractoCliente> enSuEmpresa = candidatos
                .Where(e => string.Equals(e.Empresa?.Trim(), empresaEnvio, StringComparison.Ordinal))
                .ToList();
            if (enSuEmpresa.Count == 0)
            {
                return new EleccionFacturaReembolso
                {
                    Decision = DecisionFacturaReembolso.FacturaEnOtraEmpresa,
                    EmpresaFactura = candidatos[0].Empresa?.Trim(),
                    DocumentoFactura = candidatos[0].Nº_Documento?.Trim()
                };
            }

            return new EleccionFacturaReembolso
            {
                Decision = DecisionFacturaReembolso.FacturaDelPedido,
                Movimiento = enSuEmpresa.FirstOrDefault(e => e.ImportePdte == envio.Reembolso) ?? enSuEmpresa[0]
            };
        }
    }
}
