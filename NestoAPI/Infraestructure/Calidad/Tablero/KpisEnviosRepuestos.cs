using NestoAPI.Infraestructure.Agencias.Perdidos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;

namespace NestoAPI.Infraestructure.Calidad.Tablero
{
    // Envíos perdidos por la agencia (Carlos 17/12/26): cuántos envíos de cada agencia hay que reponer porque los perdió, en porcentaje
    // (EnviosRepuestos) y en euros a coste (CosteEnviosRepuestos). Los euros solo los ven Dirección, Informática y Compras: LA MISMA regla
    // que el coste de los perdidos (ReglasEnvioPerdido.VeCoste). Definiciones en docs/claude/calidad-kpi.md.

    /// <summary>Lo que lee la fuente de una agencia en un periodo (por la fecha del ENVÍO).</summary>
    public class EnviosAgenciaKpi
    {
        public int Agencia { get; set; }
        public string NombreAgencia { get; set; }
        /// <summary>Envíos tramitados (Estado ≥ 1) con Fecha en el periodo.</summary>
        public int Envios { get; set; }
        /// <summary>De ellos, los dados por perdidos (dbo.EnviosAgenciaPerdidos, no anulados).</summary>
        public int Repuestos { get; set; }
        /// <summary>Coste de lo repuesto, sin los que han vuelto al almacén (recuperados).</summary>
        public decimal Coste { get; set; }
        /// <summary>Perdidos que luego volvieron al almacén («Ha vuelto»): cuentan como repuestos pero no como coste.</summary>
        public int Recuperados { get; set; }
    }

    public class LecturaEnviosAgenciasKpi
    {
        /// <summary>False sin dbo.EnviosAgenciaPerdidos (Scripts/EnviosAgenciaPerdidos.sql): los KPI no tienen datos.</summary>
        public bool Disponible { get; set; }
        public List<EnviosAgenciaKpi> Agencias { get; set; } = new List<EnviosAgenciaKpi>();
    }

    /// <summary>Una fila de GET api/Calidad/Agencias.</summary>
    public class CalidadAgenciaDTO
    {
        public int Agencia { get; set; }
        public string NombreAgencia { get; set; }
        public int Envios { get; set; }
        public int Repuestos { get; set; }
        /// <summary>Repuestos / envíos × 100, con un decimal; null sin envíos.</summary>
        public decimal? PorcentajeRepuestos { get; set; }
        /// <summary>Null salvo Dirección, Informática y Compras (<see cref="ReglasEnvioPerdido.VeCoste"/>).</summary>
        public decimal? Coste { get; set; }
        public int Recuperados { get; set; }
    }

    /// <summary>Los KPI con euros que no todos pueden ver (Carlos 17/12/26).</summary>
    public static class ReglaKpiCoste
    {
        /// <summary>¿Es un KPI de coste que solo ven Dirección, Informática y Compras?</summary>
        public static bool SoloConPermiso(IKpiTablero kpi) =>
            kpi != null && string.Equals(kpi.Clave, KpiCosteEnviosRepuestos.CLAVE, StringComparison.OrdinalIgnoreCase);

        public static bool PuedeVer(IKpiTablero kpi, IPrincipal usuario) => !SoloConPermiso(kpi) || ReglasEnvioPerdido.VeCoste(usuario);

        public static bool PuedeVer(string clave, IPrincipal usuario) => PuedeVer(CatalogoKpiTablero.Buscar(clave), usuario);

        /// <summary>El catálogo sin los KPI de coste (el correo semanal: su destinatario es una dirección, no se sabe si puede verlo).</summary>
        public static IReadOnlyList<IKpiTablero> SinCoste(IEnumerable<IKpiTablero> catalogo) =>
            (catalogo ?? CatalogoKpiTablero.Todos).Where(k => !SoloConPermiso(k)).ToList();
    }

    /// <summary>LA REGLA de los dos KPI (pura): de la lectura a las filas por agencia y la de la empresa.</summary>
    public static class ReglaEnviosRepuestos
    {
        public const string EMPRESA = "1";

        public static List<ValorKpi> Calcular(LecturaEnviosAgenciasKpi lectura, bool enEuros)
        {
            var valores = new List<ValorKpi>();
            if (lectura == null || !lectura.Disponible)
            {
                return valores;
            }
            List<EnviosAgenciaKpi> agencias = (lectura.Agencias ?? new List<EnviosAgenciaKpi>()).Where(a => a != null && a.Envios > 0).OrderBy(a => a.Agencia).ToList();
            if (agencias.Count == 0)
            {
                return valores;
            }
            foreach (EnviosAgenciaKpi a in agencias)
            {
                valores.Add(Valor(TipoDuenoKpi.Agencia, a.Agencia.ToString(System.Globalization.CultureInfo.InvariantCulture), Nombre(a), a.Envios, a.Repuestos, a.Coste, a.Recuperados, enEuros));
            }
            valores.Add(Valor(TipoDuenoKpi.Empresa, EMPRESA, "Todas las agencias", agencias.Sum(a => a.Envios), agencias.Sum(a => a.Repuestos),
                agencias.Sum(a => a.Coste), agencias.Sum(a => a.Recuperados), enEuros));
            return valores;
        }

        public static CalidadAgenciaDTO Fila(EnviosAgenciaKpi a, bool veCoste) => new CalidadAgenciaDTO
        {
            Agencia = a.Agencia,
            NombreAgencia = Nombre(a),
            Envios = a.Envios,
            Repuestos = a.Repuestos,
            PorcentajeRepuestos = SemanaKpi.Porcentaje(a.Repuestos, a.Envios),
            Coste = veCoste ? Math.Round(a.Coste, 2, MidpointRounding.AwayFromZero) : (decimal?)null,
            Recuperados = a.Recuperados
        };

        private static string Nombre(EnviosAgenciaKpi a) =>
            string.IsNullOrWhiteSpace(a.NombreAgencia) ? "Agencia " + a.Agencia : a.NombreAgencia.Trim();

        private static ValorKpi Valor(TipoDuenoKpi tipo, string dueno, string nombre, int envios, int repuestos, decimal coste, int recuperados, bool enEuros)
        {
            string recuperadosTexto = recuperados > 0 ? $" {recuperados} volvieron al almacén y no cuentan en el coste." : string.Empty;
            return enEuros
                ? new ValorKpi
                {
                    TipoDueno = tipo,
                    Dueno = dueno,
                    Valor = Math.Round(coste, 2, MidpointRounding.AwayFromZero),
                    Numerador = repuestos,
                    Denominador = envios,
                    Detalle = SemanaKpi.Recortar($"{nombre}: coste de reponer {repuestos} envíos perdidos de {envios} tramitados.{recuperadosTexto}")
                }
                : new ValorKpi
                {
                    TipoDueno = tipo,
                    Dueno = dueno,
                    Valor = SemanaKpi.Porcentaje(repuestos, envios),
                    Numerador = repuestos,
                    Denominador = envios,
                    Detalle = SemanaKpi.Recortar($"{nombre}: {repuestos} envíos perdidos y repuestos de {envios} tramitados.{recuperadosTexto}")
                };
        }
    }

    /// <summary>
    /// Lo común de los dos KPI de envíos repuestos (Carlos 17/12/26): por agencia y empresa, por la fecha del ENVÍO, menos es mejor; madura 28 días
    /// (un envío se da por perdido semanas después de salir) y se rehacen las 8 últimas semanas cerradas, como los demás. Sin umbrales al nacer.
    /// </summary>
    public abstract class KpiEnviosRepuestosBase : IKpiTablero
    {
        public const int DIAS_MADURACION = 28;

        public abstract string Clave { get; }
        public abstract string Nombre { get; }
        public abstract string Descripcion { get; }
        public IReadOnlyList<TipoDuenoKpi> TiposDueno { get; } = new[] { TipoDuenoKpi.Agencia, TipoDuenoKpi.Empresa };
        public abstract UnidadKpi Unidad { get; }
        public SentidoKpi Sentido => SentidoKpi.MenosEsMejor;
        public int DiasMaduracion => DIAS_MADURACION;
        public string PorQueMadura => "Un envío se da por perdido semanas después de salir: hasta entonces no se sabe si ha llegado.";
        public string AvisoProvisional => "Provisional: todavía puede subir (envíos de esa semana que se den por perdidos más adelante).";
        public bool TieneFuente => true;
        public int SemanasRecalcularSiempre => SemanaKpi.SEMANAS_RECALCULAR_POR_DEFECTO;
        protected abstract bool EnEuros { get; }

        public List<ValorKpi> Calcular(PeriodoKpi periodo, IFuentesKpi fuentes) =>
            ReglaEnviosRepuestos.Calcular(fuentes.EnviosAgencias(periodo.Lunes, periodo.Hasta), EnEuros);
    }

    /// <summary>% de envíos tramitados de cada agencia que hubo que reponer porque la agencia los perdió.</summary>
    public class KpiEnviosRepuestos : KpiEnviosRepuestosBase
    {
        public const string CLAVE = "EnviosRepuestos";

        public override string Clave => CLAVE;
        public override string Nombre => "Envíos repuestos por pérdida de la agencia";
        public override string Descripcion => "De los envíos tramitados con cada agencia en la semana, el porcentaje que la agencia perdió y hubo que " +
            "reponer al cliente (por la fecha del envío). Sin nuestro reparto propio.";
        public override UnidadKpi Unidad => UnidadKpi.Porcentaje;
        protected override bool EnEuros => false;
    }

    /// <summary>Lo mismo en euros a coste. Solo lo ven Dirección, Informática y Compras (<see cref="ReglaKpiCoste"/>).</summary>
    public class KpiCosteEnviosRepuestos : KpiEnviosRepuestosBase
    {
        public const string CLAVE = "CosteEnviosRepuestos";

        public override string Clave => CLAVE;
        public override string Nombre => "Coste de los envíos repuestos";
        public override string Descripcion => "Lo que ha costado (a precio de coste) reponer los envíos que perdió cada agencia, por la fecha del " +
            "envío. Los que luego vuelven al almacén no cuentan.";
        public override UnidadKpi Unidad => UnidadKpi.Euros;
        protected override bool EnEuros => true;
    }
}
