using NestoAPI.Infraestructure.Rapports;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Calidad.Tablero
{
    /// <summary>
    /// Cobertura de cartera (Carlos 16/12/26): de las fichas que lleva cada vendedor (calle y teléfono), cuántas distintas ha contactado en el
    /// último mes. Para que los jefes de ventas vean si una zona está sobredimensionada. LA REGLA y EL lector son los del correo diario de rapports
    /// (<see cref="ReglaCoberturaCartera"/>, <see cref="LectorCoberturaCarteraSql"/>).
    /// <list type="bullet">
    /// <item>D = el último día del periodo (el domingo de una semana entera; hoy en la semana en curso): la ventana es el mes que acaba en D, no la
    /// semana.</item>
    /// <item>La cartera es la de HOY (no hay histórico): por eso solo se recalculan siempre las 2 últimas semanas cerradas (por los rapports que se
    /// meten tarde) y una semana calculada más de 2 semanas después de su domingo lo dice en el Detalle («con la cartera del dd/MM»).</item>
    /// <item>Solo dueño Vendedor; nace sin umbrales (sin nota). Los umbrales se aprueban por PUT api/Calidad/Tablero/Umbrales (cortes previstos
    /// 75 / 85 / 95) y también dan la nota y el color en el correo diario de rapports (Carlos 16/12/26).</item>
    /// </list>
    /// </summary>
    public class KpiCoberturaCartera : IKpiTablero
    {
        public const string CLAVE = "CoberturaCartera";
        /// <summary>Las semanas cerradas que se recalculan siempre: las demás, guardadas, no se pisan con la cartera de hoy.</summary>
        public const int SEMANAS_RECALCULAR = 2;
        /// <summary>Calculada más de estos días después de D: el Detalle dice con qué cartera.</summary>
        public const int DIAS_AVISO_CARTERA = 14;
        /// <summary>Más es mejor: el mismo sentido para la nota del tablero y la del correo de rapports.</summary>
        public const SentidoKpi SENTIDO = SentidoKpi.MasEsMejor;

        public string Clave => CLAVE;
        public string Nombre => "Cobertura de cartera";
        public string Descripcion => "De los clientes que lleva (fichas de calle y de teléfono), con cuántos distintos ha hablado en el último mes " +
            "(rapports en los que se habló con la clienta; las llamadas no contactadas no cuentan). La cartera es la de hoy.";
        public IReadOnlyList<TipoDuenoKpi> TiposDueno { get; } = new[] { TipoDuenoKpi.Vendedor };
        public UnidadKpi Unidad => UnidadKpi.Porcentaje;
        public SentidoKpi Sentido => SENTIDO;
        public int DiasMaduracion => 0;
        public string PorQueMadura => null;
        public string AvisoProvisional => null;
        public bool TieneFuente => true;
        public int SemanasRecalcularSiempre => SEMANAS_RECALCULAR;

        public List<ValorKpi> Calcular(PeriodoKpi periodo, IFuentesKpi fuentes)
        {
            DateTime dia = periodo.UltimoDia;
            LecturaCoberturaCartera lectura = fuentes.CoberturaCartera(dia);
            if (lectura == null)
            {
                return new List<ValorKpi>();
            }
            string conCartera = (lectura.LeidaEl.Date - dia.Date).TotalDays > DIAS_AVISO_CARTERA
                ? $", con la cartera del {lectura.LeidaEl:dd/MM}"
                : string.Empty;
            return (lectura.Vendedores ?? new List<CoberturaCarteraVendedor>())
                .Where(v => v != null && v.Cartera > 0 && !string.IsNullOrWhiteSpace(v.Vendedor))
                .Select(v => new ValorKpi
                {
                    TipoDueno = TipoDuenoKpi.Vendedor,
                    Dueno = v.Vendedor.Trim().ToUpperInvariant(),
                    Valor = SemanaKpi.Porcentaje(v.Contactadas, v.Cartera),
                    Numerador = v.Contactadas,
                    Denominador = v.Cartera,
                    Detalle = SemanaKpi.Recortar($"{v.Texto}: clientes suyos distintos con los que ha hablado {ReglaCoberturaCartera.TextoVentana(dia)}{conCartera}.")
                })
                .OrderBy(v => v.Dueno, StringComparer.Ordinal)
                .ToList();
        }
    }
}
