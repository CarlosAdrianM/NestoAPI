using NestoAPI.Infraestructure.Calidad.Tablero;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.Rapports
{
    // «Cobertura de cartera» (Carlos 16/12/26): a cuántas fichas DISTINTAS SUYAS ha contactado cada vendedor en el último mes, frente a las que
    // lleva. Sirve a los jefes de ventas para ver si una zona está sobredimensionada. Sale en dos sitios, el correo diario de rapports y el
    // tablero de calidad (KpiCoberturaCartera), y los dos usan ESTA regla y ESTE lector. Definición en docs/claude/calidad-kpi.md,
    // «Cobertura de cartera».

    /// <summary>La cobertura de un vendedor: fichas suyas (cartera de hoy) y, de ellas, las contactadas en la ventana.</summary>
    public class CoberturaCarteraVendedor
    {
        public string Vendedor { get; set; }
        /// <summary>Fichas (cliente + contacto) de la empresa que lleva ese vendedor, por la ficha o por grupo de producto (peluquería), en estado
        /// 0 (calle) o 9 (teléfono), HOY: no hay histórico. Una ficha que lleva por los dos sitios cuenta una vez.</summary>
        public int Cartera { get; set; }
        /// <summary>De esa cartera, las fichas con algún rapport vigente (Estado 0) de ese mismo vendedor en la ventana.</summary>
        public int Contactadas { get; set; }

        public int? Porcentaje => ReglaCoberturaCartera.Porcentaje(Contactadas, Cartera);
        /// <summary>
        /// El MISMO valor que el KPI del tablero (un decimal, <see cref="SemanaKpi.Porcentaje"/>): es el que se compara con los umbrales para la
        /// nota, no el entero del texto (Carlos 16/12/26).
        /// </summary>
        public decimal? PorcentajeKpi => SemanaKpi.Porcentaje(Contactadas, Cartera);
        /// <summary>«158 de 196 (81 %)»; null sin cartera.</summary>
        public string Texto => ReglaCoberturaCartera.Texto(Contactadas, Cartera);
    }

    /// <summary>Lo que devuelve el lector para un día D: la ventana, cuándo se leyó (la cartera es la de ese momento) y una fila por vendedor.</summary>
    public class LecturaCoberturaCartera
    {
        /// <summary>D: el último día de la ventana, incluido.</summary>
        public DateTime Dia { get; set; }
        public DateTime Desde => ReglaCoberturaCartera.Desde(Dia);
        /// <summary>Exclusivo: D + 1.</summary>
        public DateTime Hasta => ReglaCoberturaCartera.Hasta(Dia);
        /// <summary>Cuándo se leyó: la cartera es la de ese día, no la de D.</summary>
        public DateTime LeidaEl { get; set; }
        public List<CoberturaCarteraVendedor> Vendedores { get; set; } = new List<CoberturaCarteraVendedor>();

        /// <summary>La del vendedor (sin distinguir mayúsculas ni espacios); null si no tiene cartera o no está.</summary>
        public CoberturaCarteraVendedor De(string vendedor)
        {
            string codigo = vendedor?.Trim();
            if (string.IsNullOrEmpty(codigo))
            {
                return null;
            }
            return (Vendedores ?? new List<CoberturaCarteraVendedor>())
                .FirstOrDefault(v => v != null && v.Cartera > 0 && string.Equals(v.Vendedor?.Trim(), codigo, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>LA REGLA de la cobertura de cartera, pura: la ventana, el porcentaje y los textos.</summary>
    public static class ReglaCoberturaCartera
    {
        public const short ESTADO_CLIENTE_CALLE = 0;
        public const short ESTADO_CLIENTE_TELEFONO = 9;
        /// <summary>Carlos 23/12/26: los distribuidores (estado 6) también son cartera: «hay que tener en cuenta las fichas de estado 0, 9 y 6».</summary>
        public const short ESTADO_CLIENTE_DISTRIBUIDOR = 6;
        /// <summary>Solo cuentan los rapports en los que se habló con la clienta (el 1, «no contactado», no).</summary>
        public const short ESTADO_RAPPORT_VIGENTE = ResumenRapportsDia.ESTADO_VIGENTE;

        /// <summary>
        /// Primer día de la ventana: un mes natural exacto que acaba en D incluido, [D.AddMonths(-1).AddDays(1), D + 1). Sin laborables, viernes
        /// ni festivos. 15/12 → 16/11; 31/03 → 01/03 (AddMonths(-1) da el 28/02).
        /// </summary>
        public static DateTime Desde(DateTime dia) => dia.Date.AddMonths(-1).AddDays(1);

        /// <summary>Fin exclusivo de la ventana: el día siguiente a D.</summary>
        public static DateTime Hasta(DateTime dia) => dia.Date.AddDays(1);

        /// <summary>Porcentaje entero (AwayFromZero); null sin cartera.</summary>
        public static int? Porcentaje(int contactadas, int cartera) =>
            cartera <= 0 ? (int?)null : (int)Math.Round(100m * contactadas / cartera, 0, MidpointRounding.AwayFromZero);

        /// <summary>«158 de 196 (81 %)»; null sin cartera (sin dato).</summary>
        public static string Texto(int contactadas, int cartera) =>
            cartera <= 0 ? null : $"{contactadas} de {cartera} ({Porcentaje(contactadas, cartera)} %)";

        /// <summary>«del 16/11 al 15/12».</summary>
        public static string TextoVentana(DateTime dia) => $"del {Desde(dia):dd/MM} al {dia.Date:dd/MM}";

        /// <summary>
        /// Los umbrales de la cobertura (CoberturaCartera, dueño Vendedor) vigentes la semana de <paramref name="dia"/>, de los que ya se han leído
        /// de dbo.CalidadKpiUmbrales. Null si no hay ninguno aprobado: entonces no hay nota ni color.
        /// </summary>
        public static UmbralesKpi UmbralesVigentes(IEnumerable<UmbralesKpi> umbrales, DateTime dia) =>
            ReglaNotaKpi.Vigente(umbrales, KpiCoberturaCartera.CLAVE, TipoDuenoKpi.Vendedor, SemanaKpi.LunesDe(dia));

        /// <summary>La nota de la cobertura de un vendedor: LA regla del tablero (<see cref="ReglaNotaKpi.Nota"/>) con el valor del KPI. Null sin umbrales.</summary>
        public static NotaKpi? Nota(CoberturaCarteraVendedor cobertura, UmbralesKpi umbrales) =>
            cobertura == null ? null : ReglaNotaKpi.Nota(cobertura.PorcentajeKpi, umbrales, KpiCoberturaCartera.SENTIDO);

        /// <summary>«158 de 198 (80 %) · Regular» con nota; sin ella, el texto de siempre. Null sin cartera.</summary>
        public static string TextoConNota(CoberturaCarteraVendedor cobertura, UmbralesKpi umbrales)
        {
            string texto = cobertura?.Texto;
            string nota = ReglaNotaKpi.Texto(Nota(cobertura, umbrales));
            return texto == null || nota == null ? texto : $"{texto} · {nota}";
        }

        /// <summary>La línea que explica la columna del correo de rapports.</summary>
        public static string Leyenda(DateTime dia) =>
            $"Cobertura de cartera: clientes suyos distintos con los que ha hablado en el último mes ({TextoVentana(dia)}), de los que lleva.";
    }

    public interface ILectorCoberturaCartera
    {
        /// <summary>Una fila por vendedor con cartera (sin el general NV ni los de baja), con la ventana que acaba en <paramref name="dia"/>.</summary>
        LecturaCoberturaCartera Leer(string empresa, DateTime dia);
    }

    /// <summary>
    /// EL lector de la cobertura de cartera: UNA consulta agrupada por vendedor, de solo lectura y con NOLOCK. Lo usan el correo diario de
    /// rapports y el tablero de calidad.
    /// </summary>
    public class LectorCoberturaCarteraSql : ILectorCoberturaCartera
    {
        internal const string NOMBRE_APLICACION = "NestoAPI (cobertura de cartera)";
        internal const int TIMEOUT_SEGUNDOS = 120;

        /// <summary>
        /// Cartera = Clientes de la empresa con Vendedor = V y Estado 0 o 9 (la clave es empresa + cliente + contacto: una fila, una ficha) MÁS
        /// las que lleva por grupo de producto (VendedoresClienteGrupoProducto, el de peluquería) con el Estado DE ESA FILA 0 o 9 y la ficha sin
        /// anular (Estado ≥ 0): cada estado vale para su asignación, como en la cartera de sugerencias (RepositorioCarteraContactoSql). La que
        /// está en los dos sitios cuenta una vez (UNION). Israel lleva su cartera solo así (Carlos 17/12/26: salía «0 de 1»).
        /// Contactadas = de ESA cartera, las fichas con algún SeguimientoCliente vigente (Estado 0) de V en [@desde, @hasta). Los rapports a
        /// fichas de otro vendedor o en otro estado no cuentan. Solo vendedores con ficha en Vendedores y Estado ≥ 0, sin el general.
        /// </summary>
        /// <summary>
        /// LA cartera (una fila por ficha y vendedor), compartida con la lista de fichas sin contactar (sugerencia 1776,
        /// <see cref="LectorFichasSinContactarSql"/>) para que las dos cuadren siempre.
        /// </summary>
        internal const string SQL_CARTERA = SQL_FICHAS_DEL_VENDEDOR + @" AND c.Estado IN (@estadoCalle, @estadoTelefono, @estadoDistribuidor)
      UNION
      " + SQL_FICHAS_POR_GRUPO + @" AND g.Estado IN (@estadoCalle, @estadoTelefono, @estadoDistribuidor) AND f.Estado >= 0";

        /// <summary>
        /// Las dos formas de llevar una ficha, SIN filtro de estado: por la ficha (Clientes.Vendedor) y por grupo de producto (peluquería). Las
        /// comparte el informe completo de clientes (sugerencia 1795), que enseña todos los estados.
        /// </summary>
        internal const string SQL_FICHAS_DEL_VENDEDOR = @"SELECT c.[Nº Cliente] AS Cliente, c.Contacto, c.Vendedor
      FROM Clientes c WITH (NOLOCK)
      WHERE c.Empresa = @empresa";
        internal const string SQL_FICHAS_POR_GRUPO = @"SELECT g.Cliente, g.Contacto, g.Vendedor
      FROM VendedoresClienteGrupoProducto g WITH (NOLOCK)
      INNER JOIN Clientes f WITH (NOLOCK) ON f.Empresa = g.Empresa AND f.[Nº Cliente] = g.Cliente AND f.Contacto = g.Contacto
      WHERE g.Empresa = @empresa";

        public const string SQL_COBERTURA_CARTERA = @"
SELECT RTRIM(a.Vendedor) AS Vendedor, COUNT(*) AS Cartera, COUNT(s.Numero) AS Contactadas
FROM (" + SQL_CARTERA + @") a
INNER JOIN Vendedores v WITH (NOLOCK) ON v.Empresa = @empresa AND v.[Número] = a.Vendedor
LEFT JOIN (SELECT DISTINCT sc.[Número] AS Numero, sc.Contacto, sc.Vendedor
           FROM SeguimientoCliente sc WITH (NOLOCK)
           WHERE sc.Empresa = @empresa AND sc.Estado = @estadoVigente AND sc.Fecha >= @desde AND sc.Fecha < @hasta
             AND sc.[Número] IS NOT NULL AND sc.Vendedor IS NOT NULL) s
       ON s.Numero = a.Cliente AND s.Contacto = a.Contacto AND s.Vendedor = a.Vendedor
WHERE v.Estado >= 0 AND a.Vendedor <> @general
GROUP BY RTRIM(a.Vendedor)
ORDER BY RTRIM(a.Vendedor)";

        private readonly string cadenaConexion;
        private readonly Func<DateTime> ahora;

        public LectorCoberturaCarteraSql(string cadenaConexion, Func<DateTime> ahora = null)
        {
            this.cadenaConexion = cadenaConexion;
            this.ahora = ahora ?? (() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Startup.ZonaHorariaPeninsular()));
        }

        public static LectorCoberturaCarteraSql DesdeConfiguracion(Func<DateTime> ahora = null)
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new LectorCoberturaCarteraSql(
                new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = NOMBRE_APLICACION }.ConnectionString, ahora);
        }

        public LecturaCoberturaCartera Leer(string empresa, DateTime dia)
        {
            var lectura = new LecturaCoberturaCartera { Dia = dia.Date, LeidaEl = ahora() };
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_COBERTURA_CARTERA, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                AnadirParametros(comando, empresa, dia);
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    lectura.Vendedores = LeerFilas(r);
                }
            }
            return lectura;
        }

        internal static void AnadirParametros(SqlCommand comando, string empresa, DateTime dia)
        {
            _ = comando.Parameters.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim() });
            _ = comando.Parameters.Add(new SqlParameter("@desde", SqlDbType.DateTime) { Value = ReglaCoberturaCartera.Desde(dia) });
            _ = comando.Parameters.Add(new SqlParameter("@hasta", SqlDbType.DateTime) { Value = ReglaCoberturaCartera.Hasta(dia) });
            _ = comando.Parameters.Add(new SqlParameter("@estadoVigente", SqlDbType.SmallInt) { Value = ReglaCoberturaCartera.ESTADO_RAPPORT_VIGENTE });
            _ = comando.Parameters.Add(new SqlParameter("@estadoCalle", SqlDbType.SmallInt) { Value = ReglaCoberturaCartera.ESTADO_CLIENTE_CALLE });
            _ = comando.Parameters.Add(new SqlParameter("@estadoTelefono", SqlDbType.SmallInt) { Value = ReglaCoberturaCartera.ESTADO_CLIENTE_TELEFONO });
            _ = comando.Parameters.Add(new SqlParameter("@estadoDistribuidor", SqlDbType.SmallInt) { Value = ReglaCoberturaCartera.ESTADO_CLIENTE_DISTRIBUIDOR });
            _ = comando.Parameters.Add(new SqlParameter("@general", SqlDbType.Char, 3) { Value = Constantes.Vendedores.VENDEDOR_GENERAL });
        }

        internal static List<CoberturaCarteraVendedor> LeerFilas(IDataReader r)
        {
            var filas = new List<CoberturaCarteraVendedor>();
            while (r.Read())
            {
                filas.Add(new CoberturaCarteraVendedor
                {
                    Vendedor = Convert.ToString(r["Vendedor"])?.Trim(),
                    Cartera = Convert.ToInt32(r["Cartera"]),
                    Contactadas = Convert.ToInt32(r["Contactadas"])
                });
            }
            return filas;
        }
    }
}
