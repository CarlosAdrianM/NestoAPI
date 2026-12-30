using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Maestros
{
    public interface ILectorCodigosMaestros
    {
        /// <summary>Los códigos de un campo del catálogo (<see cref="ReglaCodigosMaestros.CAMPOS"/>) tal y como están en su tabla.</summary>
        Task<List<CodigoMaestroDTO>> Leer(string empresa, string campo);
    }

    /// <summary>
    /// Nesto#669: la consulta FIJA de cada campo. Las tablas del EDMX, por EF; Delegaciones, Departamentos, TiposRuta, TiposApunte y Diarios no
    /// están en él y van por SqlQuery. SIN MEDIR: son tablas maestras de pocas filas.
    /// </summary>
    public class LectorCodigosMaestrosSql : ILectorCodigosMaestros
    {
        internal Func<NVEntities> CrearContexto { get; set; } = () => new NVEntities();

        private class Fila
        {
            public string Codigo { get; set; }
            public string Descripcion { get; set; }
            public bool Anulado { get; set; }
            public string Delegacion { get; set; }
        }

        internal const string SQL_DELEGACIONES = @"
SELECT RTRIM([Número]) AS Codigo, RTRIM([Descripción]) AS Descripcion, CAST(0 AS bit) AS Anulado, CAST(NULL AS varchar(10)) AS Delegacion
FROM dbo.Delegaciones WITH (NOLOCK) WHERE Empresa = @empresa";

        internal const string SQL_DEPARTAMENTOS = @"
SELECT RTRIM([Número]) AS Codigo, RTRIM([Descripción]) AS Descripcion, CAST(0 AS bit) AS Anulado, RTRIM([Delegación]) AS Delegacion
FROM dbo.Departamentos WITH (NOLOCK) WHERE Empresa = @empresa";

        internal const string SQL_TIPOS_RUTA = @"
SELECT RTRIM([Número]) AS Codigo, RTRIM([Descripción]) AS Descripcion, CAST(0 AS bit) AS Anulado, CAST(NULL AS varchar(10)) AS Delegacion
FROM dbo.TiposRuta WITH (NOLOCK) WHERE Empresa = @empresa";

        /// <summary>TiposApunte no tiene empresa: son los mismos en todas.</summary>
        internal const string SQL_TIPOS_APUNTE = @"
SELECT RTRIM([Número]) AS Codigo, RTRIM([Descripción]) AS Descripcion, CAST(0 AS bit) AS Anulado, CAST(NULL AS varchar(10)) AS Delegacion
FROM dbo.TiposApunte WITH (NOLOCK)";

        internal const string SQL_DIARIOS = @"
SELECT RTRIM([Número]) AS Codigo, RTRIM([Descripción]) AS Descripcion, CAST(CASE WHEN ISNULL(Estado, 0) < 0 THEN 1 ELSE 0 END AS bit) AS Anulado,
       CAST(NULL AS varchar(10)) AS Delegacion
FROM dbo.Diarios WITH (NOLOCK) WHERE Empresa = @empresa";

        private static readonly Dictionary<string, Func<NVEntities, string, Task<List<CodigoMaestroDTO>>>> LECTURAS =
            new Dictionary<string, Func<NVEntities, string, Task<List<CodigoMaestroDTO>>>>
            {
                { ReglaCodigosMaestros.CENTRO_COSTE, LeerCentrosCoste },
                { ReglaCodigosMaestros.DELEGACION, (db, e) => PorSql(db, SQL_DELEGACIONES, e) },
                { ReglaCodigosMaestros.DEPARTAMENTO, (db, e) => PorSql(db, SQL_DEPARTAMENTOS, e) },
                { ReglaCodigosMaestros.FORMA_VENTA, (db, e) => PorEf(db.FormasVenta.Where(f => f.Empresa == e)
                    .Select(f => new Fila { Codigo = f.Número, Descripcion = f.Descripción })) },
                { ReglaCodigosMaestros.FORMA_PAGO, (db, e) => PorEf(db.FormasPago.Where(f => f.Empresa == e)
                    .Select(f => new Fila { Codigo = f.Número, Descripcion = f.Descripción })) },
                // El Estado del vendedor no es «anulado» (0 calle, 9 teléfono…): nunca se marca
                { ReglaCodigosMaestros.VENDEDOR, (db, e) => PorEf(db.Vendedores.Where(v => v.Empresa == e)
                    .Select(v => new Fila { Codigo = v.Número, Descripcion = v.Descripción })) },
                { ReglaCodigosMaestros.RUTA, (db, e) => PorEf(db.Rutas.Where(r => r.Empresa == e)
                    .Select(r => new Fila { Codigo = r.Número, Descripcion = r.Descripción })) },
                { ReglaCodigosMaestros.TIPO_RUTA, (db, e) => PorSql(db, SQL_TIPOS_RUTA, e) },
                { ReglaCodigosMaestros.TIPO_APUNTE, (db, e) => PorSql(db, SQL_TIPOS_APUNTE, e) },
                { ReglaCodigosMaestros.DIARIO, (db, e) => PorSql(db, SQL_DIARIOS, e) },
                // Los tipos de IVA no tienen descripción: ParámetrosIVA es la combinación de los dos
                { ReglaCodigosMaestros.IVA_PRODUCTO, (db, e) => PorEf(db.ParametrosIVA.Where(p => p.Empresa == e)
                    .Select(p => p.IVA_Producto).Distinct().Select(c => new Fila { Codigo = c })) },
                { ReglaCodigosMaestros.IVA_CLIENTE_PROVEEDOR, (db, e) => PorEf(db.ParametrosIVA.Where(p => p.Empresa == e)
                    .Select(p => p.IVA_Cliente_Prov).Distinct().Select(c => new Fila { Codigo = c })) }
            };

        internal static IEnumerable<string> CamposConLectura => LECTURAS.Keys;

        public async Task<List<CodigoMaestroDTO>> Leer(string empresa, string campo)
        {
            if (!LECTURAS.TryGetValue(campo ?? string.Empty, out Func<NVEntities, string, Task<List<CodigoMaestroDTO>>> lectura))
            {
                throw new ArgumentOutOfRangeException(nameof(campo), campo, "No es un campo del catálogo de códigos maestros.");
            }
            using (NVEntities db = CrearContexto())
            {
                return await lectura(db, empresa?.Trim()).ConfigureAwait(false);
            }
        }

        private static async Task<List<CodigoMaestroDTO>> LeerCentrosCoste(NVEntities db, string empresa)
        {
            var filas = await db.CentrosCostes.Where(c => c.Empresa == empresa)
                .Select(c => new { c.Número, c.Descripción, c.Delegación, c.Departamento, c.Estado }).ToListAsync().ConfigureAwait(false);
            return filas.Select(c => new CodigoMaestroDTO
            {
                Codigo = c.Número,
                Descripcion = c.Descripción,
                Anulado = c.Estado < 0,
                Rellena = new Dictionary<string, string>
                {
                    { ReglaCodigosMaestros.DELEGACION, c.Delegación },
                    { ReglaCodigosMaestros.DEPARTAMENTO, c.Departamento }
                }
            }).ToList();
        }

        private static async Task<List<CodigoMaestroDTO>> PorEf(IQueryable<Fila> consulta) => Convertir(await consulta.ToListAsync().ConfigureAwait(false));

        private static async Task<List<CodigoMaestroDTO>> PorSql(NVEntities db, string sql, string empresa) => Convertir(
            await db.Database.SqlQuery<Fila>(sql, new SqlParameter("@empresa", SqlDbType.Char, ReglaCodigosMaestros.LONGITUD_EMPRESA) { Value = empresa })
                .ToListAsync().ConfigureAwait(false));

        private static List<CodigoMaestroDTO> Convertir(List<Fila> filas) => filas.Select(f => new CodigoMaestroDTO
        {
            Codigo = f.Codigo,
            Descripcion = f.Descripcion,
            Anulado = f.Anulado,
            DependeDe = f.Delegacion == null ? null : new Dictionary<string, string> { { ReglaCodigosMaestros.DELEGACION, f.Delegacion } }
        }).ToList();
    }
}
