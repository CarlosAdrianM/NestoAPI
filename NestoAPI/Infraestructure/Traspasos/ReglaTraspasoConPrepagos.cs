using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models.Pagos;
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
    /// <para>Carlos 14/12/26 (cobro de un enlace en un pedido vacío, hueco del traspaso): lo mismo con los ENLACES DE PAGO del pedido
    /// (<see cref="LectorEnlacesPagoPedido.Leer"/>, la lectura de siempre: por el pedido guardado y por el concepto). Uno «Pendiente» se puede
    /// pagar en cualquier momento y uno «Autorizado» ya está cobrado: con cualquiera de los dos la cabecera NO se borra (si se borraba, el
    /// cobro iba a cuenta del cliente, a un pedido que ya no existe, sin aviso). El enlace tampoco se mueve a la espejo (mismo criterio que
    /// el prepago: pendiente de decidir con Administración).</para>
    /// </summary>
    public static class ReglaTraspasoConPrepagos
    {
        public const string MOTIVO = "Traspaso a la empresa espejo: el prepago no se traspasa y la cabecera vacía se conserva con él";
        public const string MOTIVO_ENLACE = "Traspaso a la empresa espejo: el enlace de pago no se traspasa y la cabecera vacía se conserva con él";

        /// <summary>¿Se puede borrar la cabecera de origen? Solo si no le quedan líneas y no tiene prepagos sin facturar.</summary>
        public static bool SePuedeBorrarLaCabecera(int lineasRestantesOrigen, IEnumerable<PrepagoPendientePedido> prepagosOrigen)
            => SePuedeBorrarLaCabecera(lineasRestantesOrigen, prepagosOrigen, null);

        /// <summary>
        /// Carlos 14/12/26: ¿se puede borrar la cabecera de origen? Solo si no le quedan líneas, no tiene prepagos sin facturar y no tiene
        /// ningún enlace de pago pendiente o cobrado.
        /// </summary>
        public static bool SePuedeBorrarLaCabecera(int lineasRestantesOrigen, IEnumerable<PrepagoPendientePedido> prepagosOrigen,
            IEnumerable<EnlacePagoPedido> enlacesOrigen)
        {
            return lineasRestantesOrigen == 0 && !PrepagosPendientes(prepagosOrigen).Any() && !EnlacesQueRetienen(enlacesOrigen).Any();
        }

        /// <summary>Los prepagos sin facturar y con importe (un negativo también es dinero).</summary>
        public static List<PrepagoPendientePedido> PrepagosPendientes(IEnumerable<PrepagoPendientePedido> prepagosOrigen)
        {
            return (prepagosOrigen ?? Enumerable.Empty<PrepagoPendientePedido>()).Where(ReglaPrepagosSiguenLineas.EsPendiente).ToList();
        }

        /// <summary>Carlos 14/12/26: los enlaces de pago que impiden borrar la cabecera: los «Pendiente» y los «Autorizado».</summary>
        public static List<EnlacePagoPedido> EnlacesQueRetienen(IEnumerable<EnlacePagoPedido> enlacesOrigen)
        {
            return (enlacesOrigen ?? Enumerable.Empty<EnlacePagoPedido>())
                .Where(e => EnlacesPagoPedido.EstaPendiente(e) || EnlacesPagoPedido.EstaAutorizado(e))
                .ToList();
        }

        /// <summary>
        /// El aviso para quien traspasa (de usted). Null si no hay prepagos sin facturar. Con varios, la suma.
        /// </summary>
        public static string Aviso(int pedido, IEnumerable<PrepagoPendientePedido> prepagosOrigen)
            => Aviso(pedido, prepagosOrigen, null);

        /// <summary>
        /// Carlos 14/12/26: el aviso para quien traspasa (de usted), con los prepagos y los enlaces de pago que se quedan en el pedido original.
        /// Null si no hay nada. Solo con prepagos, el texto de siempre.
        /// </summary>
        public static string Aviso(int pedido, IEnumerable<PrepagoPendientePedido> prepagosOrigen, IEnumerable<EnlacePagoPedido> enlacesOrigen)
        {
            List<PrepagoPendientePedido> pendientes = PrepagosPendientes(prepagosOrigen);
            List<EnlacePagoPedido> enlaces = EnlacesQueRetienen(enlacesOrigen);
            if (!pendientes.Any() && !enlaces.Any())
            {
                return null;
            }
            if (!enlaces.Any())
            {
                decimal importe = pendientes.Sum(p => p.Importe);
                string queCobro = pendientes.Count == 1 ? "un cobro por adelantado" : "cobros por adelantado";
                return $"El pedido {pedido} tenía {queCobro} de {Euros(importe)} que no se ha traspasado a la otra empresa: " +
                    "se queda en el pedido original. Avise a Administración.";
            }

            var partes = new List<string>();
            if (pendientes.Any())
            {
                partes.Add(pendientes.Count == 1
                    ? $"un cobro por adelantado de {Euros(pendientes[0].Importe)}"
                    : $"{pendientes.Count} cobros por adelantado que suman {Euros(pendientes.Sum(p => p.Importe))}");
            }
            List<EnlacePagoPedido> cobrados = enlaces.Where(EnlacesPagoPedido.EstaAutorizado).ToList();
            if (cobrados.Any())
            {
                partes.Add(cobrados.Count == 1
                    ? $"un cobro por enlace de pago de {Euros(cobrados[0].Importe)}"
                    : $"{cobrados.Count} cobros por enlace de pago que suman {Euros(cobrados.Sum(e => e.Importe))}");
            }
            List<EnlacePagoPedido> sinPagar = enlaces.Where(EnlacesPagoPedido.EstaPendiente).ToList();
            if (sinPagar.Any())
            {
                partes.Add(sinPagar.Count == 1
                    ? $"un enlace de pago pendiente de {Euros(sinPagar[0].Importe)}"
                    : $"{sinPagar.Count} enlaces de pago pendientes que suman {Euros(sinPagar.Sum(e => e.Importe))}");
            }
            bool uno = pendientes.Count + enlaces.Count == 1;
            string texto = $"El pedido {pedido} tenía {Unir(partes)} que no {(uno ? "se ha" : "se han")} traspasado a la otra empresa: " +
                $"el pedido original se conserva vacío con {(uno ? "él" : "ellos")}.";
            if (sinPagar.Any())
            {
                texto += sinPagar.Count == 1
                    ? " Si el cliente paga el enlace, el cobro irá a ese pedido vacío, no al traspasado."
                    : " Si el cliente paga los enlaces, el cobro irá a ese pedido vacío, no al traspasado.";
            }
            return texto + " Avise a Administración.";
        }

        private static string Unir(List<string> partes)
            => partes.Count == 1 ? partes[0] : string.Join(", ", partes.Take(partes.Count - 1)) + " y " + partes[partes.Count - 1];

        /// <summary>Carlos 14/12/26: el «Anterior» del rastro en Modificaciones (Tabla «PagosTPV»): el enlace tal como está.</summary>
        public static string RastroAnteriorEnlace(EnlacePagoPedido enlace, string empresa, int pedido) => JsonConvert.SerializeObject(new
        {
            Proceso = "Traspaso a la empresa espejo con enlace de pago (Carlos 14/12/26)",
            enlace.Id,
            Empresa = empresa?.Trim(),
            Pedido = pedido,
            enlace.Importe,
            Estado = enlace.Estado?.Trim(),
            Descripcion = enlace.Descripcion?.Trim()
        });

        /// <summary>Carlos 14/12/26: el «Nuevo» del rastro de un enlace: se queda en el mismo pedido; adónde se fueron las líneas.</summary>
        public static string RastroNuevoEnlace(int pedido, string empresaDestino) => JsonConvert.SerializeObject(new
        {
            Pedido = pedido,
            LineasTraspasadasAEmpresa = empresaDestino?.Trim(),
            Motivo = MOTIVO_ENLACE
        });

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
