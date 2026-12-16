using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;

namespace NestoAPI.Infraestructure.Facturas.RestoAlContado
{
    /// <summary>Una fila de CondPagoClientes del contacto de cobro, reducida a lo que necesita la regla.</summary>
    public class CondicionPlazosFicha
    {
        public string PlazosPago { get; set; }
        public decimal ImporteMinimo { get; set; }
    }

    /// <summary>Los plazos del pedido tal como los ve la regla: cuántos plazos son y desde qué importe los admite la ficha.</summary>
    public class CondicionRestoAlContado
    {
        /// <summary>Nº de plazos de los plazos de pago (PlazosPago.[Nº Plazos]); 0 si no existen.</summary>
        public int NumeroPlazos { get; set; }
        /// <summary>El importe mínimo con el que la ficha admite esos plazos (el menor de sus filas); null si no están en la ficha.</summary>
        public decimal? ImporteMinimo { get; set; }
    }

    /// <summary>
    /// La aceptación de un pedido (tabla dbo.PedidosVentaRestoAlContado, fuera del EDMX): quién aceptó, cuándo, para qué plazos y con qué
    /// importe mínimo. Una por pedido (la última manda).
    /// </summary>
    public class AceptacionRestoAlContado
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string PlazosPago { get; set; }
        public decimal ImporteMinimo { get; set; }
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
    }

    /// <summary>Lo que hay en el pedido al facturar, leído de la BD (no de la memoria: con el contexto compartido de rutas puede ser de antes).</summary>
    public class SituacionPedidoRestoAlContado
    {
        /// <summary>Lo que entra en esta factura: el Total de las líneas en albarán (estado 2), como prdCrearFacturaVta.</summary>
        public decimal TotalQueSeFactura { get; set; }
        /// <summary>Lo que se queda sin facturar después: el Total de las líneas pendientes o en curso (-1 a 1). Ni presupuestos ni notas.</summary>
        public decimal TotalPendiente { get; set; }
        /// <summary>Alguna línea del pedido ya está facturada (estado 4): esta no es la primera factura.</summary>
        public bool HayFacturadoAntes { get; set; }
        /// <summary>El pedido tiene vencimientos puestos a mano (EfectosPedidoVenta): si suman el total, mandan ellos en el procedimiento.</summary>
        public bool HayEfectosAMano { get; set; }
    }

    /// <summary>Lo que se ha decidido para una factura.</summary>
    public class DecisionRestoAlContado
    {
        /// <summary>Esta factura se hace al contado (en vez de con los plazos del pedido).</summary>
        public bool AlContado { get; set; }
        /// <summary>Por qué no (para el registro); null si va al contado.</summary>
        public string Motivo { get; set; }
        /// <summary>
        /// Lo que le queda por facturar al pedido no llega al mínimo y se aceptó, pero no se puede hacer al contado (vencimientos a mano,
        /// primer vencimiento fijado, efectivo de 1.000 € o más): se factura con sus plazos y se dice. Null si no hay nada que decir.
        /// </summary>
        public string AvisoNoSePuede { get; set; }
        public string PlazosPedido { get; set; }
        public decimal ImporteMinimo { get; set; }
        /// <summary>Lo que le quedaba por facturar al pedido: esta factura más lo pendiente.</summary>
        public decimal ImporteQueQuedaba { get; set; }
        public AceptacionRestoAlContado Aceptacion { get; set; }

        public static DecisionRestoAlContado No(string motivo) => new DecisionRestoAlContado { Motivo = motivo };
    }

    /// <summary>Lo que viaja en la respuesta de una factura hecha al contado por esta regla (aditivo en CrearFacturaResponseDTO).</summary>
    public class RestoAlContadoFactura
    {
        public int Pedido { get; set; }
        /// <summary>Los plazos que tiene el pedido (y conserva).</summary>
        public string PlazosPedido { get; set; }
        /// <summary>Con qué plazos se ha hecho la factura (CONTADO).</summary>
        public string PlazosFactura { get; set; }
        public decimal ImporteMinimo { get; set; }
        public decimal ImporteQueQuedaba { get; set; }
        public string AceptadoPor { get; set; }
        public DateTime AceptadoEl { get; set; }
        public string Texto { get; set; }
    }

    /// <summary>
    /// Carlos 15/12/26: «El resto al contado, pero avisando antes al usuario y que lo acepte explícitamente». Un pedido «Por entregas» con
    /// plazos PARTIDOS (más de un plazo: 2/30, 3/30…) que la ficha del cliente solo admite a partir de un importe (CondPagoClientes.ImporteMínimo,
    /// p. ej. el 2858: 3/30 desde 301 €) se factura en varias veces, y hasta hoy el resto pequeño (990 € y luego 10 €) salía también a 30/60/90.
    /// <para>LA REGLA, pura. Al guardar el pedido (<see cref="HayQuePreguntar"/>): se pregunta y se guarda la aceptación con su usuario y fecha.
    /// Al facturar (<see cref="DecidirAlFacturar"/>, en el único sitio que llama a prdCrearFacturaVta): solo con la aceptación guardada y
    /// para los mismos plazos, una factura que NO es la primera del pedido y deja lo que le quedaba por facturar (esa factura más lo pendiente)
    /// por debajo del mínimo aceptado se hace al contado. El pedido conserva sus plazos.</para>
    /// <para>Por qué solo así: «el resto» admite varias lecturas (cada factura por debajo del mínimo, lo que queda del pedido, todo lo que viene
    /// después de la primera). Las tres coinciden en lo que se hace aquí; la primera factura de un pedido que se entrega en varias veces y es
    /// pequeña, NO (se factura con sus plazos, como hoy) hasta que Carlos lo decida.</para>
    /// </summary>
    public static class ReglaRestoAlContado
    {
        public const string CODIGO = "RESTO_AL_CONTADO_SIN_ACEPTAR";
        /// <summary>ParametrosUsuario empresa 1, «(defecto)». Solo «1» enciende; sin fila u otro valor, apagado.</summary>
        public const string CLAVE_INTERRUPTOR = "Facturacion.RestoAlContado";
        /// <summary>Aviso del PUT/POST a los clientes que no saben preguntar (no se ha aceptado: se factura con los plazos).</summary>
        public const string TIPO_AVISO_SIN_ACEPTAR = "RestoAlContadoSinAceptar";
        /// <summary>Aviso del PUT/POST cuando la aceptación queda guardada.</summary>
        public const string TIPO_AVISO_ACEPTADO = "RestoAlContadoAceptado";
        /// <summary>Aviso del PUT/POST cuando no se ha podido guardar la aceptación (el pedido sí).</summary>
        public const string TIPO_AVISO_NO_GUARDADO = "RestoAlContadoNoGuardado";

        private static readonly CultureInfo ES = new CultureInfo("es-ES");

        public static bool InterpretarInterruptor(string valor) => valor?.Trim() == "1";

        /// <summary>Plazos partidos: más de un plazo.</summary>
        public static bool SonPlazosPartidos(int numeroPlazos) => numeroPlazos > 1;

        public static bool MismosPlazos(string a, string b)
            => string.Equals((a ?? string.Empty).Trim(), (b ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Desde qué importe admite la ficha esos plazos: el menor ImporteMínimo de sus filas con esos plazos (el criterio de
        /// <see cref="Pagos.PoliticaImporteMinimoEfecto"/>: el mínimo es un umbral). Null si la ficha no los tiene.
        /// </summary>
        public static decimal? ImporteMinimo(IEnumerable<CondicionPlazosFicha> ficha, string plazos)
        {
            List<decimal> minimos = (ficha ?? Enumerable.Empty<CondicionPlazosFicha>())
                .Where(c => c != null && MismosPlazos(c.PlazosPago, plazos))
                .Select(c => c.ImporteMinimo)
                .ToList();
            return minimos.Count == 0 ? (decimal?)null : minimos.Min();
        }

        /// <summary>
        /// ¿Hay que pedir la aceptación al guardar? El pedido queda «Por entregas» con plazos partidos que la ficha admite desde un importe
        /// mayor que 0, y eso es NUEVO en este guardado (se crea así, pasa a «Por entregas» o cambian los plazos). Un pedido que ya estaba así
        /// no se pregunta (sin aceptación se factura como hoy). Ni notas de entrega ni presupuestos sin IVA (pasarán al contado de todos modos).
        /// </summary>
        /// <param name="modoAntes">El modo efectivo guardado; null al crear.</param>
        public static bool HayQuePreguntar(byte? modoAntes, string plazosAntes, byte modoDespues, string plazosDespues,
            CondicionRestoAlContado condicion, bool notaEntrega)
        {
            if (notaEntrega || modoDespues != Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS || condicion == null
                || !SonPlazosPartidos(condicion.NumeroPlazos) || !(condicion.ImporteMinimo > 0))
            {
                return false;
            }
            return EsNuevo(modoAntes, plazosAntes, modoDespues, plazosDespues);
        }

        /// <summary>«Por entregas» con esos plazos ya estaba guardado así: no es nuevo.</summary>
        public static bool EsNuevo(byte? modoAntes, string plazosAntes, byte modoDespues, string plazosDespues)
            => !(modoAntes == modoDespues && MismosPlazos(plazosAntes, plazosDespues));

        /// <summary>La pregunta (mensaje del 409).</summary>
        public static string Pregunta(int? pedido, string plazos, decimal minimo)
        {
            string p = (plazos ?? string.Empty).Trim();
            return $"El pedido{(pedido.HasValue && pedido.Value > 0 ? " " + pedido.Value.ToString(CultureInfo.InvariantCulture) : string.Empty)} va " +
                $"«Por entregas» con los plazos {p}, que la ficha del cliente solo admite a partir de {Euros(minimo)}. Si, después de la primera " +
                $"factura, lo que le quede por facturar al pedido no llega a {Euros(minimo)}, ese resto se facturará al contado (con la misma forma " +
                $"de pago) y no a {p}. ¿Lo acepta?";
        }

        /// <summary>El aviso para quien no sabe preguntar (Nesto viejo, NestoApp…): no se ha aceptado, así que todo sigue con sus plazos.</summary>
        public static string AvisoSinAceptar(string plazos, decimal minimo)
        {
            string p = (plazos ?? string.Empty).Trim();
            return $"El pedido va «Por entregas» con los plazos {p}, que la ficha del cliente solo admite a partir de {Euros(minimo)}. Lo que " +
                $"le quede al final por facturar, aunque no llegue a ese importe, se facturará también a {p}: para facturarlo al contado hay que " +
                "aceptarlo desde una versión del programa que lo pregunte.";
        }

        public static string AvisoAceptado(string plazos, decimal minimo, string usuario)
        {
            string p = (plazos ?? string.Empty).Trim();
            return $"Aceptado por {SinDominio(usuario)}: si, después de la primera factura, lo que le quede por facturar al pedido no llega a " +
                $"{Euros(minimo)}, se facturará al contado y no a {p}.";
        }

        public static string AvisoNoGuardado(string plazos)
            => $"No se ha podido guardar que acepta facturar el resto al contado: lo que quede se facturará con los plazos {(plazos ?? string.Empty).Trim()}, " +
               "como hasta ahora. Vuelva a guardar el pedido o avise a Informática.";

        /// <summary>El 409 (nada guardado): details.plazosPago, details.importeMinimo y details.puedeConfirmar = true. Sí → repetir con AceptaRestoAlContado = true.</summary>
        public static NestoBusinessException Error(string empresa, int? pedido, string plazos, decimal minimo)
        {
            var contexto = new ErrorContext { ErrorCode = CODIGO, Empresa = empresa?.Trim(), Pedido = pedido > 0 ? pedido : null }
                .WithData("plazosPago", (plazos ?? string.Empty).Trim())
                .WithData("importeMinimo", minimo)
                .WithData("puedeConfirmar", true);
            return new NestoBusinessException(Pregunta(pedido, plazos, minimo), contexto) { StatusCode = HttpStatusCode.Conflict };
        }

        /// <summary>
        /// LA decisión al facturar. Al contado solo si: hay aceptación para los mismos plazos, el pedido está «Por entregas» (efectivo, con la
        /// marca de «al completar» ya quitada si la ha quitado el fin de mes o «Facturar lo servido»), la factura es positiva, NO es la primera
        /// del pedido y lo que le quedaba por facturar (esta más lo pendiente) no llega al mínimo ACEPTADO. Aun así no se hace (y se dice) con
        /// vencimientos a mano, con el primer vencimiento fijado o en efectivo de 1.000 € o más (el procedimiento lo rechazaría).
        /// </summary>
        public static DecisionRestoAlContado DecidirAlFacturar(AceptacionRestoAlContado aceptacion, string plazosPedido, byte modoEfectivo,
            SituacionPedidoRestoAlContado situacion, bool fijarPrimerVto, string formaPago, string empresa)
        {
            if (aceptacion == null)
            {
                return DecisionRestoAlContado.No("Sin aceptación guardada.");
            }
            if (!MismosPlazos(aceptacion.PlazosPago, plazosPedido))
            {
                return DecisionRestoAlContado.No($"La aceptación era para los plazos {aceptacion.PlazosPago?.Trim()} y el pedido tiene {plazosPedido?.Trim()}.");
            }
            if (modoEfectivo != Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS)
            {
                return DecisionRestoAlContado.No("El pedido no está «Por entregas».");
            }
            if (situacion == null || situacion.TotalQueSeFactura <= 0)
            {
                return DecisionRestoAlContado.No("No hay nada positivo que facturar.");
            }
            if (!situacion.HayFacturadoAntes)
            {
                return DecisionRestoAlContado.No("Es la primera factura del pedido.");
            }
            decimal queda = situacion.TotalQueSeFactura + Math.Max(0, situacion.TotalPendiente);
            if (queda >= aceptacion.ImporteMinimo)
            {
                return DecisionRestoAlContado.No($"Lo que queda por facturar ({Euros(queda)}) llega al mínimo ({Euros(aceptacion.ImporteMinimo)}).");
            }
            var decision = new DecisionRestoAlContado
            {
                PlazosPedido = plazosPedido?.Trim(),
                ImporteMinimo = aceptacion.ImporteMinimo,
                ImporteQueQuedaba = queda,
                Aceptacion = aceptacion
            };
            string porque = null;
            if (situacion.HayEfectosAMano)
            {
                porque = "tiene vencimientos puestos a mano";
            }
            else if (fijarPrimerVto)
            {
                porque = "tiene fijado el primer vencimiento";
            }
            else if (string.Equals(formaPago?.Trim(), Constantes.FormasPago.EFECTIVO, StringComparison.OrdinalIgnoreCase)
                && situacion.TotalQueSeFactura >= 1000 && empresa?.Trim() != Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO)
            {
                porque = "al contado en efectivo no se pueden cobrar 1.000 € o más";
            }
            if (porque != null)
            {
                decision.Motivo = porque;
                decision.AvisoNoSePuede = $"Lo que le quedaba por facturar al pedido ({Euros(queda)}) no llega a los {Euros(aceptacion.ImporteMinimo)} " +
                    $"que la ficha exige para los plazos {plazosPedido?.Trim()}, pero se ha facturado con esos plazos porque {porque}.";
                return decision;
            }
            decision.AlContado = true;
            return decision;
        }

        /// <summary>El texto de una factura hecha al contado por esta regla (respuesta y avisos).</summary>
        public static string TextoFactura(string factura, int pedido, DecisionRestoAlContado decision)
        {
            AceptacionRestoAlContado a = decision?.Aceptacion;
            return $"Factura {factura?.Trim()}: lo que le quedaba por facturar al pedido {pedido.ToString(CultureInfo.InvariantCulture)} " +
                $"({Euros(decision?.ImporteQueQuedaba ?? 0)}) no llega a los {Euros(decision?.ImporteMinimo ?? 0)} que la ficha exige para los plazos " +
                $"{decision?.PlazosPedido}: se ha facturado al contado, como aceptó {SinDominio(a?.Usuario)}" +
                (a == null ? "." : $" el {a.Fecha.ToString("dd/MM/yyyy", ES)}.") + " El pedido conserva sus plazos.";
        }

        public static string Euros(decimal importe) => importe.ToString("N2", ES) + " €";

        public static string SinDominio(string usuario)
        {
            string u = (usuario ?? string.Empty).Trim();
            int barra = u.LastIndexOf('\\');
            return barra >= 0 ? u.Substring(barra + 1) : u;
        }
    }
}
