using NestoAPI.Infraestructure.Productos;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Calidad.Tablero
{
    // NestoAPI#914, los KPI de códigos de barras por usuario (Carlos 09/12/26): «motivar a quien usa Ariadna a poner los códigos de barras que
    // faltan (hay unos 2.400 productos sin código) sin que los metan sin control». Dos motivadores (fabricante e internos, «los dos, por
    // separado») y un contrapeso (con problemas). Definiciones en docs/claude/calidad-kpi.md, «Notas en español y KPI de códigos de barras».

    /// <summary>Una fila de dbo.ProductosCodigosBarras con Origen «Almacen» (lo que se añade desde Ariadna), tal cual.</summary>
    public class CodigoBarrasAnadidoKpi
    {
        public int Id { get; set; }
        public string Producto { get; set; }
        public string Codigo { get; set; }
        /// <summary>Quien lo añadió («NUEVAVISION\Andre»). Desde el 09/12/26 la baja ya no lo pisa (va a Modificaciones, CodigoBarrasBaja).</summary>
        public string Usuario { get; set; }
        /// <summary>Cuándo se añadió (o se volvió a activar: entonces cuenta como añadido por quien lo reactivó).</summary>
        public DateTime Fecha { get; set; }
        public bool Activo { get; set; }
        /// <summary>
        /// «Lectura de producto equivocado» (09/12/26): lecturas no casadas de Ariadna (dbo.LecturasNoCasadasAlmacen) que leyeron ESTE código como
        /// este producto cuando tocaba otro, desde que se añadió. 0 sin la tabla.
        /// </summary>
        public int LecturasEnOtroProducto { get; set; }
    }

    /// <summary>Cómo queda un código añadido para los KPI.</summary>
    public enum EstadoCodigoBarrasKpi
    {
        /// <summary>Activo y válido: cuenta para los motivadores.</summary>
        Bueno,
        /// <summary>Dado de baja o cambiado después (Activo = 0).</summary>
        DadoDeBaja,
        /// <summary>
        /// Lectura de producto equivocado CONFIRMADA (Carlos 09/12/26): Ariadna lo leyó como este producto cuando tocaba otro y después se dio de
        /// baja o se cambió. Es un problema (uno solo, aunque tenga las dos señales); se distingue de <see cref="DadoDeBaja"/> para el Detalle.
        /// </summary>
        LeidoEnOtroProducto,
        /// <summary>No es un código de barras válido (dígito de control, longitud, letras: <see cref="ValidadorGtin.MotivoNoValido"/>).</summary>
        NoValido,
        /// <summary>De baja ANTES del 09/12/26: la baja pisaba el usuario, así que no se sabe quién lo añadió. No cuenta para nadie.</summary>
        SinSaberQuien
    }

    /// <summary>LA REGLA (pura) de los KPI de códigos de barras: quién cuenta, qué es interno y qué es un problema.</summary>
    public static class ReglaCodigosBarrasKpi
    {
        /// <summary>
        /// Hasta el 09/12/26 «Dar de baja» ponía en Usuario y Fecha a quien lo daba de baja: una fila de baja anterior no dice quién la añadió.
        /// Desde entonces la baja deja Usuario y Fecha (el alta) y apunta quién la dio de baja en Modificaciones (Tabla CodigoBarrasBaja).
        /// </summary>
        public static readonly DateTime CORTE_BAJAS_CON_AUTOR = new DateTime(2026, 12, 9);

        /// <summary>Usuarios que no son personas (migraciones, procesos, la cuenta del servidor): sus códigos no cuentan para nadie.</summary>
        public static readonly IReadOnlyCollection<string> USUARIOS_SISTEMA = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NestoAPI#605", "NestoAPI", "sa", "dbo", "nuevavision", "RDS2016$", "Sync stocks nocturno", "Sistema", "(desconocido)"
        };

        /// <summary>La persona, como el preparador del tablero: sin dominio y en mayúsculas («NUEVAVISION\Andre» → «ANDRE»). Null si es del sistema.</summary>
        public static string Persona(string usuario)
        {
            string sinDominio = UsuarioAuditoriaHelper.SinDominio(usuario)?.Trim();
            if (string.IsNullOrEmpty(sinDominio) || EsDelSistema(sinDominio))
            {
                return null;
            }
            return sinDominio.ToUpperInvariant();
        }

        internal static bool EsDelSistema(string sinDominio) =>
            USUARIOS_SISTEMA.Contains(sinDominio)
            || sinDominio.EndsWith("$", StringComparison.Ordinal)                                  // cuentas de máquina
            || sinDominio.IndexOf('#') >= 0                                                       // «NestoAPI#605» y migraciones parecidas
            || sinDominio.StartsWith("Sync ", StringComparison.OrdinalIgnoreCase);                // procesos nocturnos

        /// <summary>Uno de los nuestros (EAN-13 del 29, lo genera el sistema al imprimir la etiqueta); el resto, de fabricante.</summary>
        public static bool EsInterno(CodigoBarrasAnadidoKpi c) => CodigoBarrasInterno.EsInterno(c?.Codigo);

        /// <summary>Cuenta como problema: dado de baja (con o sin lectura en otro producto) o no válido. Un código es UN problema como mucho.</summary>
        public static bool EsProblema(EstadoCodigoBarrasKpi estado) =>
            estado == EstadoCodigoBarrasKpi.DadoDeBaja || estado == EstadoCodigoBarrasKpi.LeidoEnOtroProducto || estado == EstadoCodigoBarrasKpi.NoValido;

        /// <summary>
        /// Leído como este producto cuando tocaba otro, pero SIN confirmar: sigue activo. No cuenta (lo normal es que el mozo cogiera el producto
        /// que no era, y entonces el código está bien); solo sale en el Detalle para que se vea.
        /// </summary>
        public static bool LeidoEnOtroProductoSinConfirmar(CodigoBarrasAnadidoKpi c) =>
            c.LecturasEnOtroProducto > 0 && Estado(c) == EstadoCodigoBarrasKpi.Bueno;

        public static EstadoCodigoBarrasKpi Estado(CodigoBarrasAnadidoKpi c)
        {
            if (!c.Activo)
            {
                if (c.Fecha < CORTE_BAJAS_CON_AUTOR)
                {
                    return EstadoCodigoBarrasKpi.SinSaberQuien;
                }
                return c.LecturasEnOtroProducto > 0 ? EstadoCodigoBarrasKpi.LeidoEnOtroProducto : EstadoCodigoBarrasKpi.DadoDeBaja;
            }
            return ValidadorGtin.EsCodigoValido(c.Codigo) ? EstadoCodigoBarrasKpi.Bueno : EstadoCodigoBarrasKpi.NoValido;
        }

        /// <summary>Los códigos que cuentan para alguien (de una persona, no del sistema ni sin saber quién), agrupados por persona.</summary>
        public static List<IGrouping<string, CodigoBarrasAnadidoKpi>> PorPersona(IEnumerable<CodigoBarrasAnadidoKpi> codigos) =>
            Contables(codigos)
                .GroupBy(c => Persona(c.Usuario))
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .ToList();

        /// <summary>Los de una persona y con autor conocido.</summary>
        public static List<CodigoBarrasAnadidoKpi> Contables(IEnumerable<CodigoBarrasAnadidoKpi> codigos) =>
            (codigos ?? Enumerable.Empty<CodigoBarrasAnadidoKpi>())
                .Where(c => c != null && Persona(c.Usuario) != null && Estado(c) != EstadoCodigoBarrasKpi.SinSaberQuien)
                .ToList();

        internal static string Plural(int n, string uno, string varios) => n == 1 ? uno : varios;
    }

    /// <summary>
    /// Los dos motivadores: códigos añadidos esa semana desde Ariadna que SIGUEN ACTIVOS y son válidos, por persona (tipo Preparador: el
    /// usuario de Ariadna) y de la empresa. Uno cuenta los de fabricante y otro los internos (Carlos 09/12/26: «los dos, por separado»): dos KPI
    /// porque el tablero guarda un valor por KPI y dueño, y cada cifra necesita su tendencia, su mediana del resto y, si algún día los tiene,
    /// sus umbrales. El Detalle de cada uno dice cuántos del otro hubo. Sin maduración: hay valor en curso, y el job recalcula las 8 últimas
    /// semanas, así que un código que se da de baja después deja de contar.
    /// </summary>
    public abstract class KpiCodigosBarrasAnadidos : IKpiTablero
    {
        protected abstract bool Internos { get; }
        public abstract string Clave { get; }
        public abstract string Nombre { get; }
        public abstract string Descripcion { get; }
        public IReadOnlyList<TipoDuenoKpi> TiposDueno { get; } = new[] { TipoDuenoKpi.Preparador, TipoDuenoKpi.Empresa };
        public UnidadKpi Unidad => UnidadKpi.Unidades;
        public SentidoKpi Sentido => SentidoKpi.MasEsMejor;
        public int DiasMaduracion => 0;
        public string PorQueMadura => null;
        public string AvisoProvisional => null;
        public bool TieneFuente => true;
        public int SemanasRecalcularSiempre => SemanaKpi.SEMANAS_RECALCULAR_POR_DEFECTO;

        public List<ValorKpi> Calcular(PeriodoKpi periodo, IFuentesKpi fuentes)
        {
            List<CodigoBarrasAnadidoKpi> codigos = ReglaCodigosBarrasKpi.Contables(fuentes.CodigosBarrasAnadidos(periodo.Lunes, periodo.Hasta));
            var valores = new List<ValorKpi> { Valor(TipoDuenoKpi.Empresa, Constantes.Empresas.EMPRESA_POR_DEFECTO, codigos) };
            valores.AddRange(ReglaCodigosBarrasKpi.PorPersona(codigos).Select(g => Valor(TipoDuenoKpi.Preparador, g.Key, g.ToList())));
            return valores;
        }

        private ValorKpi Valor(TipoDuenoKpi tipo, string dueno, List<CodigoBarrasAnadidoKpi> suyos)
        {
            List<CodigoBarrasAnadidoKpi> buenos = suyos.Where(c => ReglaCodigosBarrasKpi.Estado(c) == EstadoCodigoBarrasKpi.Bueno).ToList();
            int estos = buenos.Count(c => ReglaCodigosBarrasKpi.EsInterno(c) == Internos);
            int otros = buenos.Count - estos;
            int noCuentan = suyos.Count - buenos.Count;
            string queSon = Internos ? "internos (etiqueta nuestra)" : "de fabricante (leídos del envase)";
            string queOtros = Internos ? "de fabricante" : "internos";
            string detalle = $"{estos} {ReglaCodigosBarrasKpi.Plural(estos, "código", "códigos")} {queSon} añadidos esta semana, activos y válidos; " +
                $"además, {otros} {queOtros}." +
                (noCuentan > 0 ? $" Otros {noCuentan} ya no cuentan: se dieron de baja o no son válidos." : string.Empty);
            return new ValorKpi
            {
                TipoDueno = tipo,
                Dueno = dueno,
                Valor = estos,
                Numerador = estos,
                Detalle = SemanaKpi.Recortar(detalle)
            };
        }
    }

    /// <summary>Códigos de fabricante añadidos (activos y válidos): los que se leen del envase.</summary>
    public class KpiCodigosBarrasFabricante : KpiCodigosBarrasAnadidos
    {
        public const string CLAVE = "CodigosBarrasFabricante";

        protected override bool Internos => false;
        public override string Clave => CLAVE;
        public override string Nombre => "Códigos de barras de fabricante añadidos";
        public override string Descripcion => "Cuántos códigos de barras del envase ha añadido esta semana desde Ariadna a productos que no los tenían " +
            "y siguen activos y válidos. Cada uno es un producto más que se puede leer en vez de teclear.";
    }

    /// <summary>Códigos internos añadidos (activos): los del 29 que da el sistema al imprimir nuestra etiqueta.</summary>
    public class KpiCodigosBarrasInternos : KpiCodigosBarrasAnadidos
    {
        public const string CLAVE = "CodigosBarrasInternos";

        protected override bool Internos => true;
        public override string Clave => CLAVE;
        public override string Nombre => "Códigos de barras internos añadidos";
        public override string Descripcion => "Cuántos códigos internos (nuestra etiqueta, para productos sin código en el envase) se han dado esta semana " +
            "desde Ariadna y siguen activos.";
    }

    /// <summary>
    /// El contrapeso: de los códigos añadidos esa semana desde Ariadna, el porcentaje con problemas (por persona y de la empresa): dados de baja o
    /// cambiados después (Activo = 0: «Dar de baja» o el cambio del código de la ficha, que da de baja el anterior) o NO VÁLIDOS (la misma regla
    /// que el informe semanal de códigos, <see cref="ValidadorGtin.MotivoNoValido"/>). Los compartidos con otro producto NO cuentan (Carlos no
    /// lo eligió). Madura 28 días: un código mal puesto se descubre al usarlo. Las bajas de antes del 09/12/26 no cuentan para nadie
    /// (<see cref="ReglaCodigosBarrasKpi.CORTE_BAJAS_CON_AUTOR"/>).
    /// </summary>
    public class KpiCodigosBarrasProblemas : IKpiTablero
    {
        public const string CLAVE = "CodigosBarrasProblemas";
        public const int DIAS_MADURACION = 28;

        public string Clave => CLAVE;
        public string Nombre => "Códigos de barras con problemas";
        public string Descripcion => "De los códigos de barras añadidos esta semana desde Ariadna, cuántos se han tenido que dar de baja o cambiar " +
            "después (también los que se leyeron como el producto que no era y por eso se quitaron), o no son un código válido (dígito de " +
            "control o número de cifras). Los compartidos con otro producto no cuentan.";
        public IReadOnlyList<TipoDuenoKpi> TiposDueno { get; } = new[] { TipoDuenoKpi.Preparador, TipoDuenoKpi.Empresa };
        public UnidadKpi Unidad => UnidadKpi.Porcentaje;
        public SentidoKpi Sentido => SentidoKpi.MenosEsMejor;
        public int DiasMaduracion => DIAS_MADURACION;
        public string PorQueMadura => "Un código mal puesto se descubre al usarlo: se dejan cuatro semanas para que se lea en pickings y recepciones " +
            "y, si estaba mal, se dé de baja o se cambie.";
        public string AvisoProvisional => "Provisional: todavía puede subir si se da de baja o se cambia alguno de estos códigos.";
        public bool TieneFuente => true;
        public int SemanasRecalcularSiempre => SemanaKpi.SEMANAS_RECALCULAR_POR_DEFECTO;

        public List<ValorKpi> Calcular(PeriodoKpi periodo, IFuentesKpi fuentes)
        {
            List<CodigoBarrasAnadidoKpi> codigos = ReglaCodigosBarrasKpi.Contables(fuentes.CodigosBarrasAnadidos(periodo.Lunes, periodo.Hasta));
            var valores = new List<ValorKpi> { Valor(TipoDuenoKpi.Empresa, Constantes.Empresas.EMPRESA_POR_DEFECTO, codigos) };
            valores.AddRange(ReglaCodigosBarrasKpi.PorPersona(codigos).Select(g => Valor(TipoDuenoKpi.Preparador, g.Key, g.ToList())));
            return valores;
        }

        private static ValorKpi Valor(TipoDuenoKpi tipo, string dueno, List<CodigoBarrasAnadidoKpi> suyos)
        {
            int leidos = suyos.Count(c => ReglaCodigosBarrasKpi.Estado(c) == EstadoCodigoBarrasKpi.LeidoEnOtroProducto);
            int deBaja = suyos.Count(c => ReglaCodigosBarrasKpi.Estado(c) == EstadoCodigoBarrasKpi.DadoDeBaja);
            int noValidos = suyos.Count(c => ReglaCodigosBarrasKpi.Estado(c) == EstadoCodigoBarrasKpi.NoValido);
            int problemas = suyos.Count(c => ReglaCodigosBarrasKpi.EsProblema(ReglaCodigosBarrasKpi.Estado(c)));
            int sinConfirmar = suyos.Count(ReglaCodigosBarrasKpi.LeidoEnOtroProductoSinConfirmar);
            string detalle = suyos.Count == 0
                ? "Ningún código añadido esta semana."
                : $"{problemas} de {suyos.Count} códigos añadidos con problemas: " +
                  (leidos > 0 ? $"{leidos} leídos como el producto que no era y quitados, " : string.Empty) +
                  $"{deBaja} dados de baja o cambiados después y {noValidos} no válidos." +
                  (sinConfirmar > 0
                      ? $" Otros {sinConfirmar} se han leído como el producto que no era pero siguen activos: no cuentan mientras no se confirme."
                      : string.Empty);
            return new ValorKpi
            {
                TipoDueno = tipo,
                Dueno = dueno,
                Valor = SemanaKpi.Porcentaje(problemas, suyos.Count),
                Numerador = problemas,
                Denominador = suyos.Count,
                Detalle = SemanaKpi.Recortar(detalle)
            };
        }
    }
}
