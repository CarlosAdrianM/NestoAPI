using System;
using System.Globalization;

namespace NestoAPI.Infraestructure.Remesas.ModeloImpagados
{
    /// <summary>Lo que hace Administración con un recibo candidato antes de girar (GET api/Remesas/ModeloImpagados/Candidatos).</summary>
    public enum AccionImpago
    {
        Correo,
        WhatsApp,
        Llamar
    }

    /// <summary>Los umbrales de <see cref="ReglaAccionImpago"/>, tal cual, para que la pantalla y el globo digan los números sin copiarlos.</summary>
    public class UmbralesAccionImpagoDTO
    {
        public double LlamarDesde { get; set; } = ReglaAccionImpago.LLAMAR_DESDE;
        public double WhatsAppDesde { get; set; } = ReglaAccionImpago.WHATSAPP_DESDE;
        public decimal ImporteGrande { get; set; } = ReglaAccionImpago.IMPORTE_GRANDE;
        public double LlamarImporteGrandeDesde { get; set; } = ReglaAccionImpago.LLAMAR_IMPORTE_GRANDE_DESDE;
        /// <summary>02/12/26: el porcentaje de clientes del grupo de control este mes (<see cref="ReglaControlImpago"/>; 0 = sin control).</summary>
        public int ControlPorcentaje { get; set; }
    }

    /// <summary>
    /// NestoAPI#896 (Carlos, 01/12/26): qué hacer con cada recibo candidato según su probabilidad de devolución, para que Administración
    /// evite el mayor importe de impagado con el mínimo de llamadas. PURA. Los umbrales salen de la validación del 29/11 (6 meses):
    /// &lt; 5 % 3.855 recibos / 49 devueltos; 5-15 % 238 / 21; 15-30 % 119 / 30; ≥ 30 % 96 / 45. Punto de partida: revisar en enero.
    /// </summary>
    public static class ReglaAccionImpago
    {
        /// <summary>Los «casi seguros»: ~4 llamadas por semana que recogen el 31 % de las devoluciones.</summary>
        public const double LLAMAR_DESDE = 0.30;
        /// <summary>Recibo grande: se llama con menos probabilidad, porque hay mucho dinero en juego.</summary>
        public const decimal IMPORTE_GRANDE = 1000m;
        /// <summary>Probabilidad desde la que se llama por un recibo de <see cref="IMPORTE_GRANDE"/> o más.</summary>
        public const double LLAMAR_IMPORTE_GRANDE_DESDE = 0.10;
        /// <summary>WhatsApp con confirmación de lectura: ~14 por semana que recogen otro 35 % de las devoluciones.</summary>
        public const double WHATSAPP_DESDE = 0.05;

        public const string TEXTO_LLAMAR = "Llamar antes de girar";
        public const string TEXTO_WHATSAPP = "WhatsApp con confirmación de lectura";
        public const string TEXTO_CORREO = "Solo el correo de siempre";

        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");

        public static AccionImpago Decidir(double probabilidad, decimal importe)
        {
            if (probabilidad >= LLAMAR_DESDE || EsLlamadaPorImporte(probabilidad, importe))
            {
                return AccionImpago.Llamar;
            }
            return probabilidad >= WHATSAPP_DESDE ? AccionImpago.WhatsApp : AccionImpago.Correo;
        }

        /// <summary>Se llama SOLO por el importe (no llegaría a <see cref="LLAMAR_DESDE"/>).</summary>
        public static bool EsLlamadaPorImporte(double probabilidad, decimal importe) =>
            probabilidad < LLAMAR_DESDE && importe >= IMPORTE_GRANDE && probabilidad >= LLAMAR_IMPORTE_GRANDE_DESDE;

        public static string Texto(AccionImpago accion)
        {
            switch (accion)
            {
                case AccionImpago.Llamar: return TEXTO_LLAMAR;
                case AccionImpago.WhatsApp: return TEXTO_WHATSAPP;
                default: return TEXTO_CORREO;
            }
        }

        /// <summary>«recibo de 1.384,12 € con un 11,6 % de riesgo» cuando se llama por el importe; si no, null.</summary>
        public static string Motivo(double probabilidad, decimal importe) =>
            EsLlamadaPorImporte(probabilidad, importe)
                ? $"recibo de {importe.ToString("N2", ES)} € con un {(probabilidad * 100).ToString("0.#", ES)} % de riesgo"
                : null;

        /// <summary>Probabilidad × importe, a céntimos (como el total de importe en riesgo).</summary>
        public static decimal ImporteEnRiesgo(double probabilidad, decimal importe) =>
            Math.Round(importe * (decimal)probabilidad, 2, MidpointRounding.AwayFromZero);
    }
}
