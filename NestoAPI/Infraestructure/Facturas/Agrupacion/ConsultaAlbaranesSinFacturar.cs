using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>Carlos 01/12/26: una retención viva con los albaranes del mes que tiene sin facturar.</summary>
    public class RetencionFinDeMesDTO
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Nombre { get; set; }
        public DateTime Mes { get; set; }
        public string Motivo { get; set; }
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
        /// <summary>Día 15 del mes siguiente: el último en que la factura sale en plazo.</summary>
        public DateTime FechaTope { get; set; }
        public int DiasHastaTope { get; set; }
        public IList<AlbaranSinFacturar> Albaranes { get; set; } = new List<AlbaranSinFacturar>();
        public decimal Base { get; set; }
    }

    /// <summary>
    /// Carlos 01/12/26: lo que leen el aviso diario (job fin-de-mes-albaranes-pendientes), GET …/AlbaranesMesAnteriorSinFacturar y
    /// GET …/FinDeMes/Retenciones: los albaranes sin facturar de un mes cruzados con las retenciones vivas de ese mes.
    /// </summary>
    public class ConsultaAlbaranesSinFacturar
    {
        public static readonly string[] EMPRESAS_AVISO = { "1", "3" };

        private readonly ILectorAlbaranesSinFacturar lector;
        private readonly IRepositorioRetencionesFinDeMes retenciones;

        public ConsultaAlbaranesSinFacturar(ILectorAlbaranesSinFacturar lector, IRepositorioRetencionesFinDeMes retenciones)
        {
            this.lector = lector ?? throw new ArgumentNullException(nameof(lector));
            this.retenciones = retenciones ?? throw new ArgumentNullException(nameof(retenciones));
        }

        public InformeAlbaranesSinFacturar Informe(IEnumerable<string> empresas, DateTime mes, DateTime hoy)
        {
            DateTime primero = ReglaRetencionFinDeMes.PrimerDiaDelMes(mes);
            var albaranes = new List<AlbaranSinFacturar>();
            var vivas = new List<RetencionFinDeMes>();
            var nombres = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string empresa in (empresas ?? EMPRESAS_AVISO).Select(e => (e ?? string.Empty).Trim()).Where(e => e.Length > 0).Distinct())
            {
                IList<AlbaranSinFacturar> deLaEmpresa = lector.Leer(empresa, primero) ?? new List<AlbaranSinFacturar>();
                albaranes.AddRange(deLaEmpresa);
                vivas.AddRange(retenciones.Vivas(empresa, primero, primero) ?? new List<RetencionFinDeMes>());
                if (deLaEmpresa.Any())
                {
                    foreach (KeyValuePair<string, string> n in lector.Nombres(empresa, deLaEmpresa.Select(a => a.Cliente)) ?? new Dictionary<string, string>())
                    {
                        nombres[n.Key] = n.Value;
                    }
                }
            }
            return InformeAlbaranesSinFacturar.Construir(primero, hoy, albaranes, vivas, nombres);
        }

        /// <summary>Las retenciones vivas del mes en la empresa, con los albaranes de ese mes que siguen sin facturar.</summary>
        public IList<RetencionFinDeMesDTO> Retenciones(string empresa, DateTime mes, DateTime hoy)
        {
            DateTime primero = ReglaRetencionFinDeMes.PrimerDiaDelMes(mes);
            string emp = (empresa ?? string.Empty).Trim();
            IList<RetencionFinDeMes> vivas = retenciones.Vivas(emp, primero, primero) ?? new List<RetencionFinDeMes>();
            if (!vivas.Any())
            {
                return new List<RetencionFinDeMesDTO>();
            }
            IList<AlbaranSinFacturar> albaranes = lector.Leer(emp, primero) ?? new List<AlbaranSinFacturar>();
            IDictionary<string, string> nombres = lector.Nombres(emp, vivas.Select(r => r.Cliente)) ?? new Dictionary<string, string>();
            return vivas
                .OrderBy(r => r.Cliente)
                .Select(r =>
                {
                    string cliente = (r.Cliente ?? string.Empty).Trim();
                    List<AlbaranSinFacturar> suyos = albaranes
                        .Where(a => string.Equals((a.Cliente ?? string.Empty).Trim(), cliente, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(a => a.Fecha).ThenBy(a => a.Numero).ToList();
                    _ = nombres.TryGetValue(InformeAlbaranesSinFacturar.ClaveNombre(emp, cliente), out string nombre);
                    return new RetencionFinDeMesDTO
                    {
                        Empresa = emp,
                        Cliente = cliente,
                        Nombre = nombre,
                        Mes = primero,
                        Motivo = r.Motivo?.Trim(),
                        Usuario = r.Usuario?.Trim(),
                        Fecha = r.Fecha,
                        FechaTope = ReglaRetencionFinDeMes.FechaTope(primero),
                        DiasHastaTope = ReglaRetencionFinDeMes.DiasHastaTope(hoy, primero),
                        Albaranes = suyos,
                        Base = suyos.Sum(a => a.Base)
                    };
                })
                .ToList();
        }
    }
}
