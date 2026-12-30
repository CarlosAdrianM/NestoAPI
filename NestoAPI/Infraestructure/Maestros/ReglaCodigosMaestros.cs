using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Maestros
{
    /// <summary>Respuesta de GET api/CodigosMaestros (Nesto#669).</summary>
    public class CodigosMaestrosDTO
    {
        public string Empresa { get; set; }
        public List<CampoMaestroDTO> Campos { get; set; } = new List<CampoMaestroDTO>();
        /// <summary>Los campos pedidos que no están en el catálogo, tal y como han llegado.</summary>
        public List<string> NoConocidos { get; set; } = new List<string>();
    }

    public class CampoMaestroDTO
    {
        public string Campo { get; set; }
        public List<CodigoMaestroDTO> Codigos { get; set; } = new List<CodigoMaestroDTO>();
    }

    public class CodigoMaestroDTO
    {
        /// <summary>Sin relleno y con las mayúsculas y minúsculas de la tabla.</summary>
        public string Codigo { get; set; }
        public string Descripcion { get; set; }
        public bool Anulado { get; set; }
        /// <summary>Lo que se rellena solo al elegir este código: campo → código. Null si nada.</summary>
        public Dictionary<string, string> Rellena { get; set; }
        /// <summary>Con qué valor de otro campo vale este código: campo → código. Null si vale siempre.</summary>
        public Dictionary<string, string> DependeDe { get; set; }
    }

    /// <summary>
    /// Nesto#669: el catálogo CERRADO de campos con código en una tabla maestra y las reglas de la respuesta. Pura: la consulta de cada campo
    /// es fija y está en <see cref="LectorCodigosMaestrosSql"/>; de fuera solo llega el nombre del campo, nunca el de una tabla.
    /// </summary>
    public static class ReglaCodigosMaestros
    {
        public const string CENTRO_COSTE = "CentroCoste";
        public const string DELEGACION = "Delegacion";
        public const string DEPARTAMENTO = "Departamento";
        public const string FORMA_VENTA = "FormaVenta";
        public const string FORMA_PAGO = "FormaPago";
        public const string VENDEDOR = "Vendedor";
        public const string RUTA = "Ruta";
        public const string TIPO_RUTA = "TipoRuta";
        public const string TIPO_APUNTE = "TipoApunte";
        public const string DIARIO = "Diario";
        public const string IVA_PRODUCTO = "IvaProducto";
        public const string IVA_CLIENTE_PROVEEDOR = "IvaClienteProveedor";

        public static readonly IReadOnlyList<string> CAMPOS = new[]
        {
            CENTRO_COSTE, DELEGACION, DEPARTAMENTO, FORMA_VENTA, FORMA_PAGO, VENDEDOR, RUTA, TIPO_RUTA, TIPO_APUNTE, DIARIO, IVA_PRODUCTO,
            IVA_CLIENTE_PROVEEDOR
        };

        internal const int LONGITUD_EMPRESA = 3;

        /// <summary>
        /// «CentroCoste, delegacion,LoQueSea» → los del catálogo, con su nombre exacto, en el orden pedido y sin repetir; y los que no están.
        /// </summary>
        public static void Separar(string campos, out List<string> conocidos, out List<string> noConocidos)
        {
            conocidos = new List<string>();
            noConocidos = new List<string>();
            foreach (string pedido in (campos ?? string.Empty).Split(',').Select(c => c.Trim()).Where(c => c.Length > 0))
            {
                string campo = CAMPOS.FirstOrDefault(c => string.Equals(c, pedido, StringComparison.OrdinalIgnoreCase));
                List<string> lista = campo == null ? noConocidos : conocidos;
                if (!lista.Contains(campo ?? pedido, StringComparer.OrdinalIgnoreCase))
                {
                    lista.Add(campo ?? pedido);
                }
            }
        }

        /// <summary>Por qué no vale la petición (de usted), o null.</summary>
        public static string MotivoPeticionNoValida(string empresa, string campos)
        {
            if (string.IsNullOrWhiteSpace(empresa) || empresa.Trim().Length > LONGITUD_EMPRESA)
            {
                return "Indique la empresa.";
            }
            Separar(campos, out List<string> conocidos, out List<string> noConocidos);
            return conocidos.Count + noConocidos.Count == 0
                ? "Indique los campos que quiere consultar, separados por comas (por ejemplo, campos=CentroCoste,Delegacion)."
                : null;
        }

        /// <summary>
        /// Lo leído de la tabla, listo para mandar: sin relleno, sin códigos en blanco ni repetidos (el mismo código con otra dependencia no es
        /// repetido), sin claves vacías en Rellena y DependeDe (null si no queda ninguna) y por código.
        /// </summary>
        public static List<CodigoMaestroDTO> Preparar(IEnumerable<CodigoMaestroDTO> leidos)
        {
            return (leidos ?? Enumerable.Empty<CodigoMaestroDTO>())
                .Where(c => !string.IsNullOrWhiteSpace(c?.Codigo))
                .Select(c => new CodigoMaestroDTO
                {
                    Codigo = c.Codigo.Trim(),
                    Descripcion = c.Descripcion?.Trim() ?? string.Empty,
                    Anulado = c.Anulado,
                    Rellena = ConValor(c.Rellena),
                    DependeDe = ConValor(c.DependeDe)
                })
                .GroupBy(c => c.Codigo + "|" + Clave(c.DependeDe), StringComparer.Ordinal)
                .Select(g => g.First())
                .OrderBy(c => c.Codigo, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Codigo, StringComparer.Ordinal)
                .ThenBy(c => Clave(c.DependeDe), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string Clave(Dictionary<string, string> valores)
            => valores == null ? string.Empty : string.Join("|", valores.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => v.Key + "=" + v.Value));

        private static Dictionary<string, string> ConValor(Dictionary<string, string> valores)
        {
            Dictionary<string, string> con = valores?.Where(v => !string.IsNullOrWhiteSpace(v.Value)).ToDictionary(v => v.Key, v => v.Value.Trim());
            return con == null || con.Count == 0 ? null : con;
        }
    }
}
