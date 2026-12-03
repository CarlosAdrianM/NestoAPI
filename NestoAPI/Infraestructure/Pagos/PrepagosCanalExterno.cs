using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.Pagos
{
    /// <summary>Cuerpo de POST api/Prepagos/CanalExterno/Buscar.</summary>
    public class PeticionPrepagosCanalExternoDTO
    {
        public string Empresa { get; set; }
        /// <summary>Los AmazonOrderId (con o sin «FBA » delante). Como mucho <see cref="ReglaPrepagosCanalExterno.MAXIMO_IDS"/>.</summary>
        public List<string> AmazonOrderIds { get; set; }
        /// <summary>Meses hacia atrás en que se buscan los prepagos (por FechaModificacion). Null = <see cref="ReglaPrepagosCanalExterno.MESES_POR_DEFECTO"/>.</summary>
        public int? Meses { get; set; }
    }

    /// <summary>Un prepago que casa con un AmazonOrderId.</summary>
    public class PrepagoCanalExternoDetalleDTO
    {
        public int Id { get; set; }
        public int Pedido { get; set; }
        public decimal Importe { get; set; }
        public string CuentaContable { get; set; }
        public string Concepto { get; set; }
        public string Factura { get; set; }
        public DateTime FechaModificacion { get; set; }
    }

    /// <summary>El prepago en euros de un AmazonOrderId.</summary>
    public class PrepagoCanalExternoDTO
    {
        public string AmazonOrderId { get; set; }
        /// <summary>Suma de los prepagos cuyo concepto contiene el OrderId.</summary>
        public decimal Importe { get; set; }
        /// <summary>La de los prepagos si todos llevan la misma; null si difieren.</summary>
        public string CuentaContable { get; set; }
        /// <summary>El pedido de los prepagos si todos van en el mismo; null si difieren.</summary>
        public int? Pedido { get; set; }
        /// <summary>True solo si TODOS los prepagos están facturados (Factura no nula).</summary>
        public bool Facturado { get; set; }
        public int NumeroPrepagos { get; set; }
        /// <summary>Cada prepago (con más de uno, para que Nesto avise en vez de ajustar a ciegas).</summary>
        public List<PrepagoCanalExternoDetalleDTO> Detalle { get; set; } = new List<PrepagoCanalExternoDetalleDTO>();
    }

    /// <summary>Respuesta de POST api/Prepagos/CanalExterno/Buscar.</summary>
    public class RespuestaPrepagosCanalExternoDTO
    {
        /// <summary>Uno por cada OrderId que tiene algún prepago, en el orden en que se pidieron.</summary>
        public List<PrepagoCanalExternoDTO> Prepagos { get; set; } = new List<PrepagoCanalExternoDTO>();
        /// <summary>Los OrderId sin ningún prepago en la ventana.</summary>
        public List<string> NoEncontrados { get; set; } = new List<string>();
        /// <summary>Los OrderId con más de un prepago (el detalle, en <see cref="PrepagoCanalExternoDTO.Detalle"/>).</summary>
        public List<string> ConVariosPrepagos { get; set; } = new List<string>();
        /// <summary>Desde qué fecha se ha buscado.</summary>
        public DateTime Desde { get; set; }
    }

    /// <summary>La fila que lee la consulta: un prepago y el OrderId de la lista con el que casa.</summary>
    public class FilaPrepagoCanalExterno
    {
        public string OrderId { get; set; }
        public int Id { get; set; }
        public int Pedido { get; set; }
        public decimal Importe { get; set; }
        public string CuentaContable { get; set; }
        public string ConceptoAdicional { get; set; }
        public string Factura { get; set; }
        public DateTime FechaModificacion { get; set; }
    }

    /// <summary>
    /// Diferencia de cambio de Amazon (Carlos, Dirección, 03/12/26; Nesto <c>ReglaDiferenciaCambioAmazon</c>): el prepago en euros de cada
    /// AmazonOrderId, para comparar con lo que liquida Amazon en otra divisa. LA REGLA (pura): qué ids se aceptan y cómo se agrupa.
    /// El prepago de un pedido de Amazon lo apunta Nesto con el concepto «{Market} {OrderId}» o «{Market} FBA {OrderId}»
    /// (CanalExternoPedidosAmazon), así que casa si el concepto CONTIENE el OrderId. No se filtra por Origen (los de antes del
    /// 01/12/26 no lo llevan).
    /// </summary>
    public static class ReglaPrepagosCanalExterno
    {
        /// <summary>Tope de ids por llamada (los pagos de Amazon traen cientos de pedidos; uno de 600 se parte en dos llamadas).</summary>
        public const int MAXIMO_IDS = 500;
        public const int MESES_POR_DEFECTO = 12;
        public const int MESES_MAXIMO = 36;
        private const string PREFIJO_FBA = "FBA ";

        /// <summary>Letras, cifras y guiones (un AmazonOrderId es «406-1234567-1234567»): nada que haga falta escapar en un LIKE.</summary>
        private static readonly Regex FORMATO_ID = new Regex("^[A-Za-z0-9-]{5,40}$", RegexOptions.Compiled);

        /// <summary>Los ids limpios (sin espacios ni «FBA », sin repetir, en el orden de llegada) o el motivo del 400.</summary>
        public static string Normalizar(PeticionPrepagosCanalExternoDTO peticion, out List<string> ids, out int meses)
        {
            ids = new List<string>();
            meses = MESES_POR_DEFECTO;
            if (peticion == null || string.IsNullOrWhiteSpace(peticion.Empresa))
            {
                return "Falta la empresa.";
            }
            if (peticion.AmazonOrderIds == null || !peticion.AmazonOrderIds.Any(i => !string.IsNullOrWhiteSpace(i)))
            {
                return "Falta la lista de pedidos de Amazon (AmazonOrderIds).";
            }
            if (peticion.Meses.HasValue)
            {
                if (peticion.Meses.Value < 1 || peticion.Meses.Value > MESES_MAXIMO)
                {
                    return $"Los meses hacia atrás tienen que estar entre 1 y {MESES_MAXIMO}.";
                }
                meses = peticion.Meses.Value;
            }
            var vistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var malos = new List<string>();
            foreach (string bruto in peticion.AmazonOrderIds.Where(i => !string.IsNullOrWhiteSpace(i)))
            {
                string id = bruto.Trim();
                if (id.StartsWith(PREFIJO_FBA, StringComparison.OrdinalIgnoreCase))
                {
                    id = id.Substring(PREFIJO_FBA.Length).Trim();
                }
                if (!FORMATO_ID.IsMatch(id))
                {
                    malos.Add(bruto.Trim());
                    continue;
                }
                if (vistos.Add(id))
                {
                    ids.Add(id);
                }
            }
            if (malos.Any())
            {
                return $"Estos pedidos de Amazon no tienen un formato válido (solo letras, cifras y guiones): {string.Join(", ", malos.Take(10))}" +
                    (malos.Count > 10 ? "…" : ".");
            }
            if (ids.Count > MAXIMO_IDS)
            {
                return $"Como mucho {MAXIMO_IDS} pedidos de Amazon por llamada (han llegado {ids.Count}): pártalos en varias llamadas.";
            }
            return null;
        }

        /// <summary>Agrupa las filas por OrderId (solo las que de verdad lo contienen en el concepto) en el orden de <paramref name="ids"/>.</summary>
        public static RespuestaPrepagosCanalExternoDTO Agrupar(IList<string> ids, IEnumerable<FilaPrepagoCanalExterno> filas, DateTime desde)
        {
            var respuesta = new RespuestaPrepagosCanalExternoDTO { Desde = desde };
            List<FilaPrepagoCanalExterno> todas = (filas ?? Enumerable.Empty<FilaPrepagoCanalExterno>()).Where(f => f != null).ToList();
            foreach (string id in ids ?? new List<string>())
            {
                List<FilaPrepagoCanalExterno> suyas = todas
                    .Where(f => f.ConceptoAdicional != null && f.ConceptoAdicional.IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0)
                    .GroupBy(f => f.Id).Select(g => g.First()) // un prepago, una vez, aunque la consulta lo devuelva repetido
                    .OrderBy(f => f.Id)
                    .ToList();
                if (!suyas.Any())
                {
                    respuesta.NoEncontrados.Add(id);
                    continue;
                }
                List<string> cuentas = suyas.Select(f => f.CuentaContable?.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                List<int> pedidos = suyas.Select(f => f.Pedido).Distinct().ToList();
                respuesta.Prepagos.Add(new PrepagoCanalExternoDTO
                {
                    AmazonOrderId = id,
                    Importe = suyas.Sum(f => f.Importe),
                    CuentaContable = cuentas.Count == 1 ? cuentas[0] : null,
                    Pedido = pedidos.Count == 1 ? pedidos[0] : (int?)null,
                    Facturado = suyas.All(f => !string.IsNullOrWhiteSpace(f.Factura)),
                    NumeroPrepagos = suyas.Count,
                    Detalle = suyas.Select(f => new PrepagoCanalExternoDetalleDTO
                    {
                        Id = f.Id,
                        Pedido = f.Pedido,
                        Importe = f.Importe,
                        CuentaContable = f.CuentaContable?.Trim(),
                        Concepto = f.ConceptoAdicional?.Trim(),
                        Factura = string.IsNullOrWhiteSpace(f.Factura) ? null : f.Factura.Trim(),
                        FechaModificacion = f.FechaModificacion
                    }).ToList()
                });
                if (suyas.Count > 1)
                {
                    respuesta.ConVariosPrepagos.Add(id);
                }
            }
            return respuesta;
        }
    }

    public interface ILectorPrepagosCanalExterno
    {
        /// <summary>En UNA consulta, los prepagos de la empresa tocados desde <paramref name="desde"/> cuyo concepto contiene alguno de los ids.</summary>
        List<FilaPrepagoCanalExterno> Leer(string empresa, IList<string> ids, DateTime desde);
    }

    /// <summary>
    /// La lectura: una sola consulta para toda la lista. Los ids van como parámetros en una tabla derivada (VALUES, hasta 500 filas; el
    /// límite de SQL Server es 1000 filas y 2100 parámetros) y se cruzan con Prepagos por LIKE '%id%'. Un LIKE con comodín delante no
    /// puede usar índice: la consulta se acota por empresa y por FechaModificacion (la ventana de meses), y ese filtro va antes que el LIKE.
    /// </summary>
    public class LectorPrepagosCanalExternoSql : ILectorPrepagosCanalExterno
    {
        private readonly NVEntities db;

        public LectorPrepagosCanalExternoSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        internal static string Sql(int numeroIds)
        {
            if (numeroIds < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(numeroIds));
            }
            var valores = new StringBuilder();
            for (int i = 0; i < numeroIds; i++)
            {
                _ = valores.Append(i == 0 ? string.Empty : ", ").Append("(@id").Append(i).Append(')');
            }
            return @"SELECT i.OrderId, p.Id, p.Pedido, p.Importe, p.CuentaContable, p.ConceptoAdicional, p.Factura, p.FechaModificacion
FROM dbo.Prepagos p
JOIN (VALUES " + valores + @") AS i(OrderId) ON p.ConceptoAdicional LIKE N'%' + i.OrderId + N'%'
WHERE p.Empresa = @empresa AND p.FechaModificacion >= @desde";
        }

        internal static List<SqlParameter> Parametros(string empresa, IList<string> ids, DateTime desde)
        {
            var parametros = new List<SqlParameter>
            {
                new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = empresa.Trim() },
                new SqlParameter("@desde", SqlDbType.DateTime) { Value = desde }
            };
            for (int i = 0; i < ids.Count; i++)
            {
                parametros.Add(new SqlParameter("@id" + i, SqlDbType.NVarChar, 50) { Value = ids[i] });
            }
            return parametros;
        }

        public List<FilaPrepagoCanalExterno> Leer(string empresa, IList<string> ids, DateTime desde)
        {
            if (ids == null || ids.Count == 0)
            {
                return new List<FilaPrepagoCanalExterno>();
            }
            return db.Database.SqlQuery<FilaPrepagoCanalExterno>(Sql(ids.Count), Parametros(empresa, ids, desde).Cast<object>().ToArray()).ToList();
        }
    }

    /// <summary>La consulta del endpoint: valida, lee una vez y agrupa.</summary>
    public class ConsultaPrepagosCanalExterno
    {
        private readonly ILectorPrepagosCanalExterno lector;

        public ConsultaPrepagosCanalExterno(ILectorPrepagosCanalExterno lector)
        {
            this.lector = lector ?? throw new ArgumentNullException(nameof(lector));
        }

        /// <summary>La respuesta, o null con <paramref name="motivo"/> si la petición no vale (400).</summary>
        public RespuestaPrepagosCanalExternoDTO Buscar(PeticionPrepagosCanalExternoDTO peticion, DateTime hoy, out string motivo)
        {
            motivo = ReglaPrepagosCanalExterno.Normalizar(peticion, out List<string> ids, out int meses);
            if (motivo != null)
            {
                return null;
            }
            DateTime desde = hoy.Date.AddMonths(-meses);
            List<FilaPrepagoCanalExterno> filas = lector.Leer(peticion.Empresa.Trim(), ids, desde);
            return ReglaPrepagosCanalExterno.Agrupar(ids, filas, desde);
        }
    }
}
