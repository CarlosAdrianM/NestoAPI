using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento
{
    public enum DecisionDescarteEnvio
    {
        /// <summary>El descarte se respeta: lo que llega después lo hereda (lo de siempre).</summary>
        Respetar,
        /// <summary>Es evidente de qué pedido es y ese pedido se creó después del descarte: se quita y se asigna como la asignación automática.</summary>
        Quitar,
        /// <summary>Hay pedidos del proveedor creados después del descarte, pero no uno solo: el envío vuelve a «por asignar» con una nota.</summary>
        PorAsignarConNota
    }

    public class ResultadoDescarteEnvio
    {
        public DecisionDescarteEnvio Decision { get; set; }
        /// <summary>El correo con el que se descartó (el de la persona; si no lo hay, el primero).</summary>
        public CorreoSeguimientoFila Descartado { get; set; }
        public DateTime? DescartadoEl { get; set; }
        public string DescartadoPor { get; set; }
        /// <summary>Con <see cref="DecisionDescarteEnvio.Quitar"/>, el pedido.</summary>
        public CandidatoPedidoCompra Pedido { get; set; }
        /// <summary>Los candidatos en el aire creados después del descarte.</summary>
        public List<PedidoCompraEnAire> Nuevos { get; set; } = new List<PedidoCompraEnAire>();
        /// <summary>Por qué, de usted (para el rastro, la nota de «por asignar» y el reenvío); null si se respeta.</summary>
        public string Texto { get; set; }
    }

    /// <summary>
    /// 30/11/26 (Carlos: «En los casos en los que sea evidente que es ese pedido (porque es el único, por ejemplo), sí, quita el descarte.»; caso
    /// SEUR PV26-58844: descartado el 27/11 a las 9:13, el pedido 221026 de Postquam se creó a las 9:52 y los correos de las 16:57 y las 17:04 lo
    /// traían como único candidato, pero heredaron el descarte en silencio). LA REGLA (pura) de un envío DESCARTADO («no es de ninguna compra»):
    /// <list type="bullet">
    /// <item>Se respeta si se descartó ignorando su remitente (a propósito), si el envío ya llegó (<see cref="DecisionEnvio.YaLlego"/>), si no se
    /// saben los pedidos en el aire, o si ningún candidato en el aire se creó DESPUÉS del descarte (si ya existía, se descartó con él delante).</item>
    /// <item>Quitar: el envío es inequívoco con el mismo criterio que la aplicación automática (<see cref="DecisionEnvio.Unico"/>: un solo pedido
    /// candidato, <see cref="ReglaAsignacionInequivoca"/>) y ese pedido sigue en el aire y se creó después del descarte.</item>
    /// <item>Por asignar con nota: hay candidatos creados después del descarte pero no uno solo.</item>
    /// </list>
    /// Creado = lo primero que se sabe del pedido: el primer envío (PedidosCompraEnvios) o CabPedidoCmp.[Fecha Modificación], el menor; sin
    /// ninguna, no cuenta como creado después. Momento del descarte = el del correo descartado por una persona (no «(automático)», que es heredado).
    /// </summary>
    public static class ReglaDescarteEnvio
    {
        public static ResultadoDescarteEnvio Decidir(DecisionEnvio decision, IEnumerable<PedidoCompraEnAire> enAire, Func<string, bool> remitenteIgnorado = null)
        {
            var resultado = new ResultadoDescarteEnvio { Decision = DecisionDescarteEnvio.Respetar };
            if (decision == null || !decision.Descartado)
            {
                return resultado;
            }
            List<CorreoSeguimientoFila> descartados = decision.Correos.Where(f => f.Descartado == true).ToList();
            CorreoSeguimientoFila porPersona = descartados
                .Where(f => !string.Equals(f.AplicadoPor?.Trim(), ServicioAplicacionCorreosCompras.APLICADO_POR_AUTOMATICO, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.AplicadoEl ?? f.Recibido).ThenBy(f => f.Id).FirstOrDefault()
                ?? descartados.OrderBy(f => f.AplicadoEl ?? f.Recibido).ThenBy(f => f.Id).FirstOrDefault();
            resultado.Descartado = porPersona;
            resultado.DescartadoEl = porPersona?.AplicadoEl ?? porPersona?.Recibido;
            resultado.DescartadoPor = porPersona?.AplicadoPor?.Trim();
            if (porPersona == null || enAire == null || decision.YaLlego
                || (remitenteIgnorado != null && descartados.Any(f => !string.IsNullOrWhiteSpace(f.RemitenteDireccion) && remitenteIgnorado(f.RemitenteDireccion.Trim()))))
            {
                return resultado;
            }
            var porClave = new Dictionary<string, PedidoCompraEnAire>(StringComparer.OrdinalIgnoreCase);
            foreach (PedidoCompraEnAire p in enAire.Where(p => p != null))
            {
                porClave[AsignadorPedidosCompra.Clave(p.Empresa, p.Pedido)] = p;
            }
            resultado.Nuevos = decision.Candidatos
                .Select(c => porClave.TryGetValue(AsignadorPedidosCompra.Clave(c.Empresa, c.Pedido), out PedidoCompraEnAire p) ? p : null)
                .Where(p => p != null && Creado(p).HasValue && Creado(p).Value > resultado.DescartadoEl.Value)
                .GroupBy(p => AsignadorPedidosCompra.Clave(p.Empresa, p.Pedido)).Select(g => g.First())
                .OrderBy(p => p.Pedido).ToList();
            if (!resultado.Nuevos.Any())
            {
                return resultado;
            }
            CandidatoPedidoCompra unico = decision.Unico;
            if (unico != null && resultado.Nuevos.Any(p => AsignadorPedidosCompra.Clave(p.Empresa, p.Pedido) == AsignadorPedidosCompra.Clave(unico.Empresa, unico.Pedido)))
            {
                resultado.Decision = DecisionDescarteEnvio.Quitar;
                resultado.Pedido = unico;
                PedidoCompraEnAire pedido = resultado.Nuevos.First(p => p.Pedido == unico.Pedido);
                resultado.Texto = $"Estaba descartado desde el {Fecha(resultado.DescartadoEl)}{Por(resultado.DescartadoPor)}; el pedido {unico.Pedido} se creó " +
                    $"después ({Fecha(Creado(pedido))}) y es el único candidato del envío: se quita el descarte.";
                return resultado;
            }
            resultado.Decision = DecisionDescarteEnvio.PorAsignarConNota;
            resultado.Texto = $"Se descartó el {Fecha(resultado.DescartadoEl)}{Por(resultado.DescartadoPor)}; desde entonces hay " +
                (resultado.Nuevos.Count == 1 ? "un pedido" : "pedidos") + " de ese proveedor: " + string.Join(", ", resultado.Nuevos.Select(p => p.Pedido)) + ".";
            return resultado;
        }

        /// <summary>Lo primero que se sabe del pedido (primer envío o [Fecha Modificación], el menor); null si nada.</summary>
        public static DateTime? Creado(PedidoCompraEnAire pedido)
        {
            List<DateTime> fechas = new[] { pedido?.FechaPrimerEnvio, pedido?.FechaEnvio }.Where(f => f.HasValue).Select(f => f.Value).ToList();
            return fechas.Any() ? fechas.Min() : (DateTime?)null;
        }

        private static string Fecha(DateTime? fecha) => fecha?.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) ?? "(sin fecha)";

        private static string Por(string usuario) => string.IsNullOrWhiteSpace(usuario) ? string.Empty : " por " + usuario;
    }
}
