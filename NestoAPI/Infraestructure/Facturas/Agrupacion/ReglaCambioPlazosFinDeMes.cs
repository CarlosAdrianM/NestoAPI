using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>
    /// Carlos 01/12/26 (Facturación): cambiar la forma y los plazos de pago de un grupo del fin de mes desde la vista previa
    /// (PUT api/FacturacionRutas/FinDeMes/Grupos/Plazos). Lo mismo que hace el PUT de un pedido con esos campos, en puro.
    /// </summary>
    public static class ReglaCambioPlazosFinDeMes
    {
        /// <summary>El cliente de la clave del grupo («empresa|cliente|contacto o *|IVA»), o null si no tiene esa forma.</summary>
        public static string ClienteDeLaClave(string clave)
        {
            string[] partes = (clave ?? string.Empty).Split('|');
            // La quinta parte es el pedido de un grupo propio «Al completar» (novedad 1811).
            return (partes.Length == 4 || partes.Length == 5) && !string.IsNullOrWhiteSpace(partes[1]) ? partes[1].Trim() : null;
        }

        /// <summary>
        /// La cuenta que queda en el pedido, como el PUT: si la forma de pago la exige, la del pedido o, si no tiene, la de la
        /// ficha; si no la exige, ninguna. Null con <paramref name="cccObligatorio"/> = la forma la exige y no hay ninguna.
        /// </summary>
        public static string CccResultante(bool cccObligatorio, string cccPedido, string cccFicha)
        {
            if (!cccObligatorio)
            {
                return null;
            }
            return !string.IsNullOrWhiteSpace(cccPedido) ? cccPedido
                : !string.IsNullOrWhiteSpace(cccFicha) ? cccFicha
                : null;
        }

        public static string MotivoSinCcc(IEnumerable<int> pedidos, string formaPago)
        {
            List<int> lista = (pedidos ?? Enumerable.Empty<int>()).Distinct().OrderBy(p => p).ToList();
            if (!lista.Any())
            {
                return null;
            }
            string cuales = lista.Count == 1 ? $"el pedido {lista[0]} no tiene" : $"los pedidos {string.Join(", ", lista)} no tienen";
            return $"La forma de pago {formaPago?.Trim()} exige una cuenta bancaria (CCC) y {cuales} ninguna, ni en el pedido ni en la ficha del cliente: póngasela en la ficha o elija otra forma de pago.";
        }

        public static string MotivoEfectosAMano(IEnumerable<int> pedidos)
        {
            List<int> lista = (pedidos ?? Enumerable.Empty<int>()).Distinct().OrderBy(p => p).ToList();
            if (!lista.Any())
            {
                return null;
            }
            string cuales = lista.Count == 1 ? $"El pedido {lista[0]} tiene" : $"Los pedidos {string.Join(", ", lista)} tienen";
            return $"{cuales} los vencimientos puestos a mano: la factura saldría con esos vencimientos y no con los plazos. Cámbielos o quítelos en el pedido y vuelva a sacar la vista previa.";
        }

        /// <summary>
        /// El primer vencimiento del pedido con los plazos nuevos, como al crearlo: fecha del pedido + días + meses del primer
        /// plazo, ajustado a los días de pago. Si el pedido lo tiene fijado (FijarPrimerVto), no se toca. Sin fecha o sin plazos,
        /// el que tenía.
        /// </summary>
        public static DateTime? PrimerVencimiento(DateTime? fechaPedido, DatosPlazosPago plazos, IEnumerable<int> diasPago, bool fijarPrimerVto, DateTime? actual)
        {
            if (fijarPrimerVto || !fechaPedido.HasValue || plazos == null)
            {
                return actual;
            }
            DateTime bruto = fechaPedido.Value.Date.AddDays(plazos.DiasPrimerPlazo).AddMonths(plazos.MesesPrimerPlazo);
            return CalculadoraVencimientosPrevistos.AjustarDiasPago(bruto, diasPago);
        }
    }

    /// <summary>Carlos 01/12/26: lo que pide PUT …/FinDeMes/Grupos/Plazos, ya limpio.</summary>
    public class OpcionesCambioPlazosFinDeMes
    {
        public string Empresa { get; set; }
        public DateTime FechaCorte { get; set; }
        public string Clave { get; set; }
        public string Huella { get; set; }
        /// <summary>Null = no cambia.</summary>
        public string FormaPago { get; set; }
        public string PlazosPago { get; set; }
        public bool Ensayo { get; set; }
    }

    /// <summary>Carlos 01/12/26: respuesta de PUT …/FinDeMes/Grupos/Plazos.</summary>
    public class CambioPlazosGrupoFinDeMes
    {
        /// <summary>true = no se ha escrito nada: es cómo quedaría.</summary>
        public bool Ensayo { get; set; }
        /// <summary>El grupo recalculado tal como lo daría la vista previa (con su Huella nueva y su PlazoLegal).</summary>
        public GrupoPreviaFinDeMes Grupo { get; set; }
        public IList<CambioPlazosPedidoFinDeMes> Pedidos { get; set; } = new List<CambioPlazosPedidoFinDeMes>();
        public IList<string> Avisos { get; set; } = new List<string>();
    }

    public class CambioPlazosPedidoFinDeMes
    {
        public int Pedido { get; set; }
        public string FormaPagoAnterior { get; set; }
        public string PlazosPagoAnterior { get; set; }
        public DateTime? PrimerVencimientoAnterior { get; set; }
        public string FormaPago { get; set; }
        public string PlazosPago { get; set; }
        public DateTime? PrimerVencimiento { get; set; }
        /// <summary>true = la cuenta bancaria del pedido ha cambiado (se ha puesto la de la ficha o se ha quitado).</summary>
        public bool CccCambiada { get; set; }
    }
}
