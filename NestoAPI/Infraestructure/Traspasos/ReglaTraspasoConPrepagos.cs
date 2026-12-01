using NestoAPI.Infraestructure.PedidosVenta;
using Newtonsoft.Json;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Traspasos
{
    /// <summary>
    /// Lo que devuelve el traspaso a la empresa espejo a quien lo llama: los avisos para quien factura (de usted). Vacío lo normal.
    /// </summary>
    public class ResultadoTraspasoEmpresa
    {
        public List<string> Avisos { get; set; } = new List<string>();
    }

    /// <summary>
    /// Prepagos y traspaso a la empresa espejo (Carlos, Dirección, 01/12/26: «el único miedo es que se borre el prepago o se "pierda"
    /// antes de ser contabilizado»). El traspaso (<see cref="ServicioTraspasoEmpresa.TraspasarPedidoAEmpresa"/>) borraba la cabecera
    /// del pedido de origen cuando se quedaba sin líneas y, por la FK de Prepagos a CabPedidoVta con ON DELETE CASCADE, sus prepagos
    /// sin facturar desaparecían SIN RASTRO (ni el vigilante de huérfanos los veía).
    /// <para>LA REGLA (pura): si la cabecera de origen tiene algún prepago SIN FACTURAR (Factura NULL, Importe ≠ 0, la misma definición
    /// que <see cref="ReglaPrepagosSiguenLineas.EsPendiente"/>), NO se borra: se queda vacía con su prepago (el vigilante
    /// <c>prepagos-huerfanos</c> la saca al día siguiente y Administración la ve). El prepago NO se mueve a la otra empresa (la cuenta
    /// y el asiento son de la empresa de origen: decisión pendiente con Administración). El resto del traspaso sigue igual.</para>
    /// </summary>
    public static class ReglaTraspasoConPrepagos
    {
        public const string MOTIVO = "Traspaso a la empresa espejo: el prepago no se traspasa y la cabecera vacía se conserva con él";

        /// <summary>¿Se puede borrar la cabecera de origen? Solo si no le quedan líneas y no tiene prepagos sin facturar.</summary>
        public static bool SePuedeBorrarLaCabecera(int lineasRestantesOrigen, IEnumerable<PrepagoPendientePedido> prepagosOrigen)
        {
            return lineasRestantesOrigen == 0 && !PrepagosPendientes(prepagosOrigen).Any();
        }

        /// <summary>Los prepagos sin facturar y con importe (un negativo también es dinero).</summary>
        public static List<PrepagoPendientePedido> PrepagosPendientes(IEnumerable<PrepagoPendientePedido> prepagosOrigen)
        {
            return (prepagosOrigen ?? Enumerable.Empty<PrepagoPendientePedido>()).Where(ReglaPrepagosSiguenLineas.EsPendiente).ToList();
        }

        /// <summary>
        /// El aviso para quien traspasa (de usted). Null si no hay prepagos sin facturar. Con varios, la suma.
        /// </summary>
        public static string Aviso(int pedido, IEnumerable<PrepagoPendientePedido> prepagosOrigen)
        {
            List<PrepagoPendientePedido> pendientes = PrepagosPendientes(prepagosOrigen);
            if (!pendientes.Any())
            {
                return null;
            }
            decimal importe = pendientes.Sum(p => p.Importe);
            string queCobro = pendientes.Count == 1 ? "un cobro por adelantado" : "cobros por adelantado";
            return $"El pedido {pedido} tenía {queCobro} de {Euros(importe)} que no se ha traspasado a la otra empresa: " +
                "se queda en el pedido original. Avise a Administración.";
        }

        /// <summary>El «Anterior» del rastro en Modificaciones (Tabla «Prepagos», como la medida 1): el prepago tal como está.</summary>
        public static string RastroAnterior(PrepagoPendientePedido prepago) => JsonConvert.SerializeObject(new
        {
            Proceso = "Traspaso a la empresa espejo con prepago (Carlos 01/12/26)",
            prepago.Id,
            Empresa = prepago.Empresa?.Trim(),
            prepago.Pedido,
            prepago.Importe,
            Cuenta = prepago.CuentaContable?.Trim(),
            Concepto = prepago.ConceptoAdicional?.Trim()
        });

        /// <summary>El «Nuevo» del rastro: el prepago se queda en el mismo pedido y empresa; adónde se fueron las líneas.</summary>
        public static string RastroNuevo(int pedido, string empresaDestino) => JsonConvert.SerializeObject(new
        {
            Pedido = pedido,
            LineasTraspasadasAEmpresa = empresaDestino?.Trim(),
            Motivo = MOTIVO
        });

        internal static string Euros(decimal importe) =>
            importe.ToString("N2", CultureInfo.GetCultureInfo("es-ES")) + " €";
    }
}
