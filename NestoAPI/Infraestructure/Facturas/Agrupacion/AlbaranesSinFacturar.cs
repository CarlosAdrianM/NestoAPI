using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>Carlos 01/12/26: un albarán sin facturar (líneas en estado albarán con ese número).</summary>
    public class AlbaranSinFacturar
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public int Numero { get; set; }
        public DateTime? Fecha { get; set; }
        public int Pedido { get; set; }
        public decimal Base { get; set; }
        /// <summary>Albarán a 0 € (se marca aparte en el aviso).</summary>
        public bool BaseCero => Base == 0;
    }

    /// <summary>Carlos 01/12/26: los albaranes sin facturar de un cliente y, si la tiene, su retención.</summary>
    public class ClienteAlbaranesSinFacturar
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Nombre { get; set; }
        public IList<AlbaranSinFacturar> Albaranes { get; set; } = new List<AlbaranSinFacturar>();
        public decimal Base { get; set; }
        /// <summary>Null si no está retenido.</summary>
        public string Motivo { get; set; }
        public string Usuario { get; set; }
        public DateTime? FechaRetencion { get; set; }
        public bool Retenido => Usuario != null;
    }

    /// <summary>
    /// Carlos 01/12/26: los albaranes de un mes que siguen sin facturar, separando retenidos y no retenidos (GET
    /// api/FacturacionRutas/AlbaranesMesAnteriorSinFacturar y el aviso diario del 8 al 15).
    /// </summary>
    public class InformeAlbaranesSinFacturar
    {
        public DateTime Mes { get; set; }
        public DateTime FechaTope { get; set; }
        public int DiasHastaTope { get; set; }
        public string Texto { get; set; }
        public IList<ClienteAlbaranesSinFacturar> Retenidos { get; set; } = new List<ClienteAlbaranesSinFacturar>();
        public IList<ClienteAlbaranesSinFacturar> NoRetenidos { get; set; } = new List<ClienteAlbaranesSinFacturar>();
        /// <summary>Los albaranes a 0 € (de retenidos y no retenidos), aparte.</summary>
        public IList<AlbaranSinFacturar> AlbaranesBaseCero { get; set; } = new List<AlbaranSinFacturar>();
        public int Albaranes { get; set; }
        public decimal Base { get; set; }
        /// <summary>Novedad 1811: los pedidos «Al completar» sin completar. Solo en el aviso diario a Facturación (no sale por el endpoint).</summary>
        [Newtonsoft.Json.JsonIgnore]
        public AvisoAlCompletarFinDeMes AlCompletar { get; set; }

        /// <summary>
        /// Pura: agrupa por empresa y cliente, cruza con las retenciones vivas del mes y separa. Los clientes, por base descendente.
        /// </summary>
        public static InformeAlbaranesSinFacturar Construir(DateTime mes, DateTime hoy, IEnumerable<AlbaranSinFacturar> albaranes,
            IEnumerable<RetencionFinDeMes> retenciones, IDictionary<string, string> nombres = null)
        {
            DateTime primero = ReglaRetencionFinDeMes.PrimerDiaDelMes(mes);
            List<AlbaranSinFacturar> lista = (albaranes ?? Enumerable.Empty<AlbaranSinFacturar>()).Where(a => a != null).ToList();
            List<RetencionFinDeMes> vivas = (retenciones ?? Enumerable.Empty<RetencionFinDeMes>())
                .Where(r => r != null && r.FechaFin == null && ReglaRetencionFinDeMes.PrimerDiaDelMes(r.Mes) == primero)
                .ToList();
            var informe = new InformeAlbaranesSinFacturar
            {
                Mes = primero,
                FechaTope = ReglaRetencionFinDeMes.FechaTope(primero),
                DiasHastaTope = ReglaRetencionFinDeMes.DiasHastaTope(hoy, primero),
                Texto = ReglaRetencionFinDeMes.TextoPlazo(hoy, primero),
                Albaranes = lista.Count,
                Base = lista.Sum(a => a.Base)
            };
            foreach (var porCliente in lista
                .GroupBy(a => new { Empresa = (a.Empresa ?? string.Empty).Trim(), Cliente = (a.Cliente ?? string.Empty).Trim() })
                .Select(g => new { g.Key, Albaranes = g.OrderBy(a => a.Fecha).ThenBy(a => a.Numero).ToList() })
                .OrderByDescending(g => g.Albaranes.Sum(a => a.Base)).ThenBy(g => g.Key.Cliente))
            {
                RetencionFinDeMes retencion = vivas.FirstOrDefault(r =>
                    string.Equals((r.Empresa ?? string.Empty).Trim(), porCliente.Key.Empresa, StringComparison.OrdinalIgnoreCase)
                    && string.Equals((r.Cliente ?? string.Empty).Trim(), porCliente.Key.Cliente, StringComparison.OrdinalIgnoreCase));
                string nombre = null;
                _ = nombres?.TryGetValue(ClaveNombre(porCliente.Key.Empresa, porCliente.Key.Cliente), out nombre);
                var cliente = new ClienteAlbaranesSinFacturar
                {
                    Empresa = porCliente.Key.Empresa,
                    Cliente = porCliente.Key.Cliente,
                    Nombre = nombre,
                    Albaranes = porCliente.Albaranes,
                    Base = porCliente.Albaranes.Sum(a => a.Base),
                    Motivo = retencion?.Motivo?.Trim(),
                    Usuario = retencion?.Usuario?.Trim(),
                    FechaRetencion = retencion?.Fecha
                };
                (cliente.Retenido ? informe.Retenidos : informe.NoRetenidos).Add(cliente);
            }
            informe.AlbaranesBaseCero = lista.Where(a => a.BaseCero).OrderBy(a => a.Cliente).ThenBy(a => a.Numero).ToList();
            return informe;
        }

        public static string ClaveNombre(string empresa, string cliente) => $"{(empresa ?? string.Empty).Trim()}|{(cliente ?? string.Empty).Trim()}";
    }

    public interface ILectorAlbaranesSinFacturar
    {
        /// <summary>
        /// Los albaranes de ese mes que siguen sin facturar: líneas en estado albarán (2) con fecha de albarán en el mes, de pedidos
        /// que no son nota de entrega (lo mismo que coge el fin de mes, sin mirar el periodo de facturación).
        /// </summary>
        IList<AlbaranSinFacturar> Leer(string empresa, DateTime mes);

        /// <summary>El nombre de la ficha principal de cada cliente (clave <see cref="InformeAlbaranesSinFacturar.ClaveNombre"/>).</summary>
        IDictionary<string, string> Nombres(string empresa, IEnumerable<string> clientes);
    }

    /// <summary>Por EF, con proyección (LinPedidoVta en estado 2 son pocas: al facturar pasan a 4).</summary>
    public class LectorAlbaranesSinFacturarEf : ILectorAlbaranesSinFacturar
    {
        private const int TROZO = 500;
        private readonly NVEntities db;

        public LectorAlbaranesSinFacturarEf(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public IList<AlbaranSinFacturar> Leer(string empresa, DateTime mes)
        {
            string emp = (empresa ?? string.Empty).Trim();
            DateTime desde = ReglaRetencionFinDeMes.PrimerDiaDelMes(mes);
            DateTime hasta = desde.AddMonths(1);
            short albaran = Constantes.EstadosLineaVenta.ALBARAN;
            // Con proyección: EF no sigue nada.
            var lineas = db.LinPedidoVtas
                .Where(l => l.Empresa == emp && l.Estado == albaran && l.Fecha_Albarán >= desde && l.Fecha_Albarán < hasta
                    && !l.CabPedidoVta.NotaEntrega)
                .Select(l => new { l.Nº_Cliente, l.Nº_Albarán, l.Fecha_Albarán, l.Número, l.Base_Imponible })
                .ToList();
            return lineas
                .GroupBy(l => new { Cliente = (l.Nº_Cliente ?? string.Empty).Trim(), Numero = l.Nº_Albarán ?? 0 })
                .Select(g => new AlbaranSinFacturar
                {
                    Empresa = emp,
                    Cliente = g.Key.Cliente,
                    Numero = g.Key.Numero,
                    Fecha = g.Min(l => l.Fecha_Albarán),
                    Pedido = g.Min(l => l.Número),
                    Base = g.Sum(l => l.Base_Imponible)
                })
                .OrderBy(a => a.Cliente).ThenBy(a => a.Numero)
                .ToList();
        }

        public IDictionary<string, string> Nombres(string empresa, IEnumerable<string> clientes)
        {
            string emp = (empresa ?? string.Empty).Trim();
            var nombres = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<string> lista = (clientes ?? Enumerable.Empty<string>()).Select(c => (c ?? string.Empty).Trim()).Where(c => c.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            for (int i = 0; i < lista.Count; i += TROZO)
            {
                List<string> trozo = lista.Skip(i).Take(TROZO).ToList();
                foreach (var ficha in db.Clientes
                    .Where(c => c.Empresa == emp && trozo.Contains(c.Nº_Cliente))
                    .Select(c => new { c.Nº_Cliente, c.ClientePrincipal, c.Nombre })
                    .ToList()
                    .OrderByDescending(c => c.ClientePrincipal))
                {
                    string clave = InformeAlbaranesSinFacturar.ClaveNombre(emp, ficha.Nº_Cliente);
                    if (!nombres.ContainsKey(clave))
                    {
                        nombres[clave] = ficha.Nombre?.Trim();
                    }
                }
            }
            return nombres;
        }
    }
}
