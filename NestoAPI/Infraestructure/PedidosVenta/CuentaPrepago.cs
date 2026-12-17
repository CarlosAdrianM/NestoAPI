using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>Una cuenta del plan de cuentas, lo justo para comprobar la de un prepago.</summary>
    public class CuentaPlanPrepago
    {
        public string Cuenta { get; set; }
        public string Nombre { get; set; }
        public short Estado { get; set; }
    }

    /// <summary>Lo que decide <see cref="ReglaCuentaPrepago"/>: el motivo del 400 (null si se guarda) y los avisos de los automáticos.</summary>
    public class ResultadoCuentasPrepago
    {
        public string Motivo { get; set; }
        public List<string> AvisosAutomaticos { get; set; } = new List<string>();
    }

    /// <summary>
    /// Prepagos (Carlos 17/12/26): un prepago no se guarda con una cuenta que no existe o que está anulada en el plan de cuentas
    /// (<c>PlanCuentas.Estado</c> &lt; <see cref="Constantes.Cuentas.ESTADO_ACTIVA"/>): al facturar, su cobro iría a una cuenta muerta. PURA.
    /// <list type="bullet">
    /// <item>Solo se miran los que cambian: uno NUEVO (sin factura y sin otro guardado sin factura con su concepto, que es como los casa
    /// <c>AplicarPrepagosAlModificar</c>) o uno guardado sin factura al que le cambia la cuenta. Lo guardado que no cambia no se toca: los
    /// pedidos viejos se siguen guardando.</item>
    /// <item>Sin cuenta, como antes (no se mira).</item>
    /// <item>Un cobro automático (<see cref="ReglaPrepagoAutomatico.EsAutomatico"/>: canal externo, tienda, enlace, financiera) NUNCA se
    /// pierde: con la cuenta anulada se guarda igual y se avisa por ELMAH.</item>
    /// </list>
    /// </summary>
    public static class ReglaCuentaPrepago
    {
        /// <summary>Los prepagos del guardado que hay que comprobar (ver la regla).</summary>
        public static List<PrepagoDTO> AComprobar(IEnumerable<PrepagoDTO> delGuardado, IEnumerable<Prepago> guardadosSinFactura)
        {
            List<Prepago> guardados = (guardadosSinFactura ?? Enumerable.Empty<Prepago>()).Where(p => p != null && p.Factura == null).ToList();
            var resultado = new List<PrepagoDTO>();
            foreach (PrepagoDTO prepago in (delGuardado ?? Enumerable.Empty<PrepagoDTO>()).Where(p => p != null && p.Factura == null))
            {
                string cuenta = Limpia(prepago.CuentaContable);
                if (cuenta == null)
                {
                    continue;
                }
                Prepago guardado = guardados.FirstOrDefault(g => g.ConceptoAdicional == prepago.ConceptoAdicional);
                if (guardado != null && string.Equals(Limpia(guardado.CuentaContable), cuenta, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                resultado.Add(prepago);
            }
            return resultado;
        }

        /// <summary>Con las cuentas leídas del plan (las que no están, no existen): el 400 de los puestos a mano y los avisos de los automáticos.</summary>
        public static ResultadoCuentasPrepago Decidir(IEnumerable<PrepagoDTO> aComprobar, IEnumerable<CuentaPlanPrepago> cuentasDelPlan, string empresa)
        {
            Dictionary<string, CuentaPlanPrepago> cuentas = (cuentasDelPlan ?? Enumerable.Empty<CuentaPlanPrepago>())
                .Where(c => Limpia(c?.Cuenta) != null)
                .GroupBy(c => Limpia(c.Cuenta), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var resultado = new ResultadoCuentasPrepago();
            var motivos = new List<string>();
            foreach (PrepagoDTO prepago in aComprobar ?? Enumerable.Empty<PrepagoDTO>())
            {
                string cuenta = Limpia(prepago.CuentaContable);
                if (cuenta == null)
                {
                    continue;
                }
                bool existe = cuentas.TryGetValue(cuenta, out CuentaPlanPrepago delPlan);
                if (existe && delPlan.Estado >= Constantes.Cuentas.ESTADO_ACTIVA)
                {
                    continue;
                }
                string texto = existe ? MensajeAnulada(cuenta, Limpia(delPlan.Nombre), prepago) : MensajeNoExiste(cuenta, empresa, prepago);
                if (ReglaPrepagoAutomatico.EsAutomatico(prepago.Origen))
                {
                    resultado.AvisosAutomaticos.Add(texto);
                }
                else
                {
                    motivos.Add(texto);
                }
            }
            resultado.Motivo = motivos.Any() ? string.Join(" ", motivos) : null;
            return resultado;
        }

        /// <summary>«La cuenta 55500049 (Amazon UK) del prepago «Transferencia» está anulada: elija otra cuenta para el prepago.»</summary>
        public static string MensajeAnulada(string cuenta, string nombre, PrepagoDTO prepago)
            => $"La cuenta {cuenta}{(string.IsNullOrEmpty(nombre) ? string.Empty : $" ({nombre})")} del prepago {Descripcion(prepago)} está anulada en el " +
                "plan de cuentas: elija otra cuenta para el prepago.";

        /// <summary>«La cuenta 5720001 del prepago «…» no existe en el plan de cuentas de la empresa 1: elija otra cuenta para el prepago.»</summary>
        public static string MensajeNoExiste(string cuenta, string empresa, PrepagoDTO prepago)
            => $"La cuenta {cuenta} del prepago {Descripcion(prepago)} no existe en el plan de cuentas de la empresa {Limpia(empresa)}: elija otra " +
                "cuenta para el prepago.";

        /// <summary>El aviso de ELMAH de un cobro automático que se guarda con la cuenta mal.</summary>
        public static string AvisoAutomatico(string empresa, int pedido, string origen, string motivo)
            => $"[Prepago con cuenta anulada] Pedido {pedido} (empresa {Limpia(empresa)}), prepago automático ({OrigenesPrepago.Normalizar(origen) ?? origen}): " +
                $"{motivo} Se ha guardado igual para no perder el cobro: corrija la cuenta (o reactívela) antes de facturar.";

        private static string Descripcion(PrepagoDTO prepago)
        {
            string concepto = Limpia(prepago?.ConceptoAdicional);
            return concepto != null
                ? $"«{concepto}»"
                : $"de {(prepago?.Importe ?? 0).ToString("N2", CultureInfo.GetCultureInfo("es-ES"))} €";
        }

        private static string Limpia(string texto)
        {
            string limpio = texto?.Trim();
            return string.IsNullOrEmpty(limpio) ? null : limpio;
        }
    }

    /// <summary>
    /// Prepagos (Carlos 17/12/26): el servicio de <see cref="ReglaCuentaPrepago"/> en el POST y el PUT de los pedidos. UNA consulta al plan de
    /// cuentas, y solo si hay prepagos que comprobar. Si no se puede leer el plan, se guarda como antes (y ELMAH): no se bloquea un pedido
    /// por no poder comprobarlo.
    /// </summary>
    public class ComprobacionCuentasPrepago
    {
        private readonly Func<string, IReadOnlyCollection<string>, List<CuentaPlanPrepago>> leer;
        private readonly Action<string, Exception> registrar;

        public ComprobacionCuentasPrepago(Func<string, IReadOnlyCollection<string>, List<CuentaPlanPrepago>> leer, Action<string, Exception> registrar = null)
        {
            this.leer = leer;
            this.registrar = registrar ?? ((mensaje, ex) => ElmahHelper.Log(new Exception(mensaje, ex)));
        }

        /// <summary>La lectura de verdad: las cuentas pedidas de la empresa en una consulta.</summary>
        public static ComprobacionCuentasPrepago DesdeBd(NVEntities db) => new ComprobacionCuentasPrepago((empresa, cuentas) =>
        {
            List<string> lista = cuentas.ToList();
            return db.PlanCuentas
                .Where(p => p.Empresa == empresa && lista.Contains(p.Nº_Cuenta))
                .Select(p => new CuentaPlanPrepago { Cuenta = p.Nº_Cuenta, Nombre = p.Concepto, Estado = p.Estado })
                .ToList();
        });

        /// <summary>El motivo del 400 (de usted) o null. Los automáticos con la cuenta mal se guardan y se apuntan en ELMAH. Nunca lanza.</summary>
        public string Motivo(string empresa, int pedido, IEnumerable<PrepagoDTO> delGuardado, IEnumerable<Prepago> guardadosSinFactura)
        {
            List<PrepagoDTO> aComprobar = ReglaCuentaPrepago.AComprobar(delGuardado, guardadosSinFactura);
            if (!aComprobar.Any())
            {
                return null;
            }
            List<string> cuentas = aComprobar.Select(p => p.CuentaContable.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            List<CuentaPlanPrepago> delPlan;
            try
            {
                delPlan = leer(empresa?.Trim(), cuentas) ?? new List<CuentaPlanPrepago>();
            }
            catch (Exception ex)
            {
                Registrar($"[Prepago con cuenta anulada] Pedido {pedido}: no se ha podido comprobar la cuenta de sus prepagos ({string.Join(", ", cuentas)}); " +
                    $"se guarda como antes: {ex.Message}", ex);
                return null;
            }
            ResultadoCuentasPrepago resultado = ReglaCuentaPrepago.Decidir(aComprobar, delPlan, empresa);
            foreach (PrepagoDTO automatico in aComprobar.Where(p => ReglaPrepagoAutomatico.EsAutomatico(p.Origen)))
            {
                ResultadoCuentasPrepago suyo = ReglaCuentaPrepago.Decidir(new[] { automatico }, delPlan, empresa);
                foreach (string aviso in suyo.AvisosAutomaticos)
                {
                    Registrar(ReglaCuentaPrepago.AvisoAutomatico(empresa, pedido, automatico.Origen, aviso), null);
                }
            }
            return resultado.Motivo;
        }

        private void Registrar(string mensaje, Exception ex)
        {
            try
            {
                registrar(mensaje, ex);
            }
            catch
            {
                // Un aviso que no se puede apuntar no cambia el guardado
            }
        }
    }
}
