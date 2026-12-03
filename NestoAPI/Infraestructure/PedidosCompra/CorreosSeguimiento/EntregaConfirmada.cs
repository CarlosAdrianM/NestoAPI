using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento
{
    /// <summary>
    /// 03/12/26: otro envío (otro grupo de <see cref="MismoEnvio"/>) aplicado al MISMO pedido que aún no se ha entregado: lo suyo no se adelanta
    /// por la entrega de este. <see cref="Ordenes"/> = las líneas de su aviso (LineasAplicadas); null si se aplicó a todo el pedido (entonces
    /// se reconoce lo suyo por las fechas que puso, <see cref="Fechas"/>).
    /// </summary>
    public class EnvioVivoDelPedido
    {
        public List<DateTime> Fechas { get; set; } = new List<DateTime>();
        public List<int> Ordenes { get; set; }
    }

    /// <summary>
    /// 03/12/26 (Carlos: «En el caso en que la agencia diga que ya está entregado, pero en Nesto el pedido tenga una fecha de recepción futura,
    /// sí habría que actualizarla.»; caso 221028 de Anubis, DHL 0879493413, entregado el 02/12 a las 12:26 con la recepción en el 03/12). LA
    /// REGLA (pura) de la ENTREGA CONFIRMADA por la agencia: las líneas de ESE envío que siguen en el aire (sin albarán) con fecha de recepción
    /// POSTERIOR a hoy pasan a hoy (el día en que se procesa el correo: la mercancía ya está dentro, aunque sea fuera de horario o no laborable).
    /// Las de hoy o antes (o sin fecha) no se tocan. Solo las del envío:
    /// <list type="bullet">
    /// <item>con líneas del aviso del proveedor (<see cref="PeticionAplicacionFecha.Ordenes"/>), solo esas (lo hace ya el repositorio);</item>
    /// <item>no las de OTRO envío vivo del mismo pedido (<see cref="EnvioVivoDelPedido"/>): sus líneas del aviso o, si se aplicó a todo el pedido,
    /// las que tienen una fecha que puso él y no este;</item>
    /// <item>si el propio envío tiene otro bulto que aún no ha llegado (su día de llegada es posterior a hoy), nada (<see cref="FaltaOtroBulto"/>).</item>
    /// </list>
    /// </summary>
    public static class ReglaEntregaConfirmada
    {
        public const string MOTIVO_RASTRO = "Entrega confirmada por la agencia: la mercancía ya está dentro y la fecha de recepción futura pasa a hoy.";

        /// <summary>
        /// Los otros envíos (de <paramref name="todos"/>, sin los correos de <paramref name="envio"/>) aplicados a ese pedido y sin entregar.
        /// </summary>
        public static List<EnvioVivoDelPedido> OtrosEnviosVivos(IEnumerable<CorreoSeguimientoFila> todos, IEnumerable<CorreoSeguimientoFila> envio,
            string empresa, int pedido)
        {
            var propios = new HashSet<string>((envio ?? Enumerable.Empty<CorreoSeguimientoFila>()).Where(f => f != null).Select(Clave));
            List<CorreoSeguimientoFila> resto = (todos ?? Enumerable.Empty<CorreoSeguimientoFila>())
                .Where(f => f != null && !propios.Contains(Clave(f))).ToList();
            string clave = AsignadorPedidosCompra.Clave(empresa, pedido);
            var vivos = new List<EnvioVivoDelPedido>();
            foreach (List<CorreoSeguimientoFila> grupo in MismoEnvio.Agrupar(resto))
            {
                List<CorreoSeguimientoFila> aplicados = grupo
                    .Where(f => f.PedidoAplicado.HasValue && AsignadorPedidosCompra.Clave(f.EmpresaAplicada, f.PedidoAplicado.Value) == clave).ToList();
                if (!aplicados.Any() || grupo.Any(EntregaConfirmadaCorreo.Es))
                {
                    continue;
                }
                List<List<LineaCasadaAviso>> lineas = aplicados.Select(f => LineasAvisoCorreo.LeerAplicadas(f.LineasAplicadas)).ToList();
                vivos.Add(new EnvioVivoDelPedido
                {
                    Fechas = ReglaIntentoEntregaFallido.FechasPuestasPorElEnvio(grupo, empresa, pedido),
                    Ordenes = lineas.All(l => l != null && l.Any()) ? lineas.SelectMany(l => l).Select(l => l.NumeroOrden).Distinct().ToList() : null
                });
            }
            return vivos;
        }

        private static string Clave(CorreoSeguimientoFila f) => f.Id > 0 ? "#" + f.Id.ToString(CultureInfo.InvariantCulture) : "m" + f.MensajeId;

        /// <summary>
        /// ¿El envío tiene otro bulto que aún no ha llegado? Su día de llegada (<see cref="ReglaFechaRecepcionPorCorreo.DiaDeLlegada"/>, un bulto
        /// entregado = el día de su correo) es posterior a <paramref name="hoy"/>. Devuelve ese día, o null si todo ha llegado.
        /// </summary>
        public static DateTime? FaltaOtroBulto(IEnumerable<CorreoSeguimientoFila> envio, DateTime hoy, Func<DateTime, bool> esFestivo = null)
        {
            DateTime? dia = ReglaFechaRecepcionPorCorreo.LlegadaDelEnvio((envio ?? Enumerable.Empty<CorreoSeguimientoFila>()).Where(f => f != null).ToList());
            return dia.HasValue && dia.Value.Date > hoy.Date ? dia.Value.Date : (DateTime?)null;
        }

        /// <summary>
        /// De las líneas (las del envío, ya limitadas por el repositorio a las del aviso si las hay), las que se adelantan a
        /// <see cref="PeticionAplicacionFecha.Fecha"/> (hoy) y las que se respetan por ser de otro envío vivo. Sin
        /// <see cref="PeticionAplicacionFecha.EntregaConfirmada"/>, todas y ninguna respetada (lo de siempre). PURA (la usan el repositorio de
        /// verdad, dentro de su transacción, y el de las pruebas).
        /// </summary>
        public static (List<LineaCompraCorreo> Adelantan, List<LineaCompraCorreo> DeOtroEnvio) Filtrar(IEnumerable<LineaCompraCorreo> lineas,
            PeticionAplicacionFecha peticion)
        {
            List<LineaCompraCorreo> todas = (lineas ?? Enumerable.Empty<LineaCompraCorreo>()).Where(l => l != null).ToList();
            if (peticion?.EntregaConfirmada != true)
            {
                return (todas, new List<LineaCompraCorreo>());
            }
            DateTime hoy = peticion.Fecha.Date;
            List<LineaCompraCorreo> futuras = todas.Where(l => l.FechaRecepcion.HasValue && l.FechaRecepcion.Value.Date > hoy).ToList();
            var fechasPropias = new HashSet<DateTime>((peticion.FechasDelEnvio ?? new List<DateTime>()).Select(d => d.Date));
            HashSet<int> ordenesPropias = peticion.Ordenes == null ? null : new HashSet<int>(peticion.Ordenes);
            List<EnvioVivoDelPedido> otros = (peticion.OtrosEnvios ?? new List<EnvioVivoDelPedido>()).Where(o => o != null).ToList();
            bool DeOtro(LineaCompraCorreo l) => otros.Any(o => o.Ordenes != null
                ? o.Ordenes.Contains(l.NumeroOrden) && (ordenesPropias == null || !ordenesPropias.Contains(l.NumeroOrden))
                : (o.Fechas ?? new List<DateTime>()).Any(d => d.Date == l.FechaRecepcion.Value.Date) && !fechasPropias.Contains(l.FechaRecepcion.Value.Date));
            List<LineaCompraCorreo> deOtro = futuras.Where(DeOtro).ToList();
            return (futuras.Where(l => !deOtro.Contains(l)).ToList(), deOtro);
        }

        private static readonly CultureInfo es = new CultureInfo("es-ES");
        private static string Dia(DateTime fecha) => fecha.ToString("dd/MM/yyyy", es);

        /// <summary>Por qué no se adelanta nada, de usted (para el reenvío): las líneas del envío ya tenían hoy o antes, o son de otro envío.</summary>
        public static string PorQueNo(IEnumerable<LineaCompraCorreo> lineasDelEnvio, int lineasDeOtroEnvio, DateTime hoy, int pedido)
        {
            List<LineaCompraCorreo> lineas = (lineasDelEnvio ?? Enumerable.Empty<LineaCompraCorreo>()).Where(l => l != null).ToList();
            if (lineasDeOtroEnvio > 0)
            {
                return $"las líneas del pedido de compra {pedido} con fecha posterior a hoy son de otro envío que aún no ha llegado: no se tocan";
            }
            List<DateTime> fechas = lineas.Where(l => l.FechaRecepcion.HasValue).Select(l => l.FechaRecepcion.Value.Date).Distinct().OrderBy(d => d).ToList();
            if (!fechas.Any())
            {
                return $"las líneas del pedido de compra {pedido} no tienen fecha de recepción: no se pone ninguna";
            }
            string cuales = fechas.Count == 1 ? $"la fecha {Dia(fechas[0])}" : $"fechas del {Dia(fechas.First())} al {Dia(fechas.Last())}";
            return $"el pedido de compra {pedido} ya tiene {cuales}, hoy ({Dia(hoy)}) o antes: no se cambia ninguna fecha";
        }

        /// <summary>Por qué no se adelanta: otro bulto del mismo envío aún no ha llegado.</summary>
        public static string PorQueNoOtroBulto(DateTime dia) =>
            $"otro bulto del mismo envío aún no ha llegado (se espera el {Dia(dia)}): no se adelanta ninguna fecha";
    }
}
