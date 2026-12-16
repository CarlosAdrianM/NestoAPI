using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo
{
    /// <summary>Una fila de dbo.ComprasFacturasCorreoSombra (lo reconocido de un adjunto; nunca el PDF).</summary>
    public class FilaFacturaCorreoSombra
    {
        public int Id { get; set; }
        public string MensajeId { get; set; }
        public DateTime Recibido { get; set; }
        public string Remitente { get; set; }
        public string Asunto { get; set; }
        public string NombreAdjunto { get; set; }
        public string TipoAdjunto { get; set; }
        public long Tamano { get; set; }
        public string Huella { get; set; }
        public string Certeza { get; set; }
        public string TipoDocumento { get; set; }
        public string Empresa { get; set; }
        public string Proveedor { get; set; }
        public string NombreProveedor { get; set; }
        public string PorQueProveedor { get; set; }
        public string NumeroFactura { get; set; }
        public DateTime? FechaFactura { get; set; }
        public decimal? BaseImponible { get; set; }
        public decimal? ImporteIva { get; set; }
        public decimal? Total { get; set; }
        public int? PedidoCompra { get; set; }
        public string FacturaRegistrada { get; set; }
        /// <summary>Los pedidos que cuadran, separados por comas (solo si hay varios).</summary>
        public string Candidatos { get; set; }
        /// <summary>Los motivos, separados por « | ».</summary>
        public string Motivos { get; set; }
        public DateTime FechaCaptura { get; set; }
    }

    /// <summary>Lo que se pide a la base de datos para reconocer los adjuntos de UN correo.</summary>
    public class PeticionDatosFacturasCorreo
    {
        public List<string> Nifs { get; set; } = new List<string>();
        public List<string> Direcciones { get; set; } = new List<string>();
        public List<string> Dominios { get; set; } = new List<string>();
        public List<string> Numeros { get; set; } = new List<string>();
        public List<string> Huellas { get; set; } = new List<string>();
    }

    public interface IRepositorioFacturasCorreoSombra
    {
        /// <summary>¿Está dbo.ComprasFacturasCorreoSombra (Scripts/DocumentosProveedor_FacturasCorreoSombra.sql)? Nunca lanza: si no se puede saber, false.</summary>
        bool ExisteTabla();
        /// <summary>Las claves «MensajeId|NombreAdjunto» ya guardadas de lo recibido desde <paramref name="desde"/>.</summary>
        HashSet<string> ClavesGuardadas(DateTime desde);
        /// <summary>Inserta si no está (idempotente por MensajeId + NombreAdjunto). false si ya estaba.</summary>
        bool Guardar(FilaFacturaCorreoSombra fila);
        List<FilaFacturaCorreoSombra> Leer(DateTime desde, int maximo);
        DatosFacturasCorreo LeerDatos(PeticionDatosFacturasCorreo peticion);
    }

    /// <summary>SQL de la sombra (tabla fuera del EDMX) y de los datos de reconocimiento. Solo lectura salvo el INSERT en la sombra.</summary>
    public class RepositorioFacturasCorreoSombraSql : IRepositorioFacturasCorreoSombra
    {
        public const string TABLA = "dbo.ComprasFacturasCorreoSombra";
        private const int MAXIMO_VALORES_IN = 50;

        internal const string SQL_EXISTE_TABLA = "SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.ComprasFacturasCorreoSombra', N'U') IS NULL THEN 0 ELSE 1 END AS bit)";

        internal const string COLUMNAS = "Id, MensajeId, Recibido, Remitente, Asunto, NombreAdjunto, TipoAdjunto, Tamano, Huella, Certeza, TipoDocumento, " +
            "RTRIM(Empresa) AS Empresa, RTRIM(Proveedor) AS Proveedor, NombreProveedor, PorQueProveedor, NumeroFactura, CAST(FechaFactura AS datetime) AS FechaFactura, " +
            "BaseImponible, ImporteIva, Total, PedidoCompra, RTRIM(FacturaRegistrada) AS FacturaRegistrada, Candidatos, Motivos, FechaCaptura";

        internal const string SQL_LEER = "SELECT TOP (@maximo) " + COLUMNAS + " FROM dbo.ComprasFacturasCorreoSombra WITH (NOLOCK) WHERE Recibido >= @desde ORDER BY Recibido DESC, Id";

        internal const string SQL_CLAVES = "SELECT MensajeId + N'|' + NombreAdjunto FROM dbo.ComprasFacturasCorreoSombra WITH (NOLOCK) WHERE Recibido >= @desde";

        internal const string SQL_GUARDAR = @"
IF NOT EXISTS (SELECT 1 FROM dbo.ComprasFacturasCorreoSombra WITH (UPDLOCK, HOLDLOCK) WHERE MensajeId = @MensajeId AND NombreAdjunto = @NombreAdjunto)
BEGIN
    INSERT INTO dbo.ComprasFacturasCorreoSombra (MensajeId, Recibido, Remitente, Asunto, NombreAdjunto, TipoAdjunto, Tamano, Huella, Certeza,
        TipoDocumento, Empresa, Proveedor, NombreProveedor, PorQueProveedor, NumeroFactura, FechaFactura, BaseImponible, ImporteIva, Total,
        PedidoCompra, FacturaRegistrada, Candidatos, Motivos)
    VALUES (@MensajeId, @Recibido, @Remitente, @Asunto, @NombreAdjunto, @TipoAdjunto, @Tamano, @Huella, @Certeza,
        @TipoDocumento, @Empresa, @Proveedor, @NombreProveedor, @PorQueProveedor, @NumeroFactura, @FechaFactura, @BaseImponible, @ImporteIva, @Total,
        @PedidoCompra, @FacturaRegistrada, @Candidatos, @Motivos);
    SELECT CAST(1 AS bit);
END
ELSE
    SELECT CAST(0 AS bit);";

        internal const string SQL_NIFS_PROPIOS = "SELECT RTRIM(NIF) FROM dbo.Empresas WITH (NOLOCK) WHERE NIF IS NOT NULL";

        /// <summary>{0} = condiciones (NIF, correo de un contacto, dominio de un contacto o de la web), unidas con OR.</summary>
        internal const string SQL_PROVEEDORES = @"
SELECT RTRIM(p.Empresa) AS Empresa, RTRIM(p.[Número]) AS Proveedor, RTRIM(p.Nombre) AS Nombre, RTRIM(p.[CIF/NIF]) AS Nif, RTRIM(p.Web) AS Web
FROM dbo.Proveedores p WITH (NOLOCK)
WHERE p.Empresa IN (@empresa, @espejo) AND ({0})";

        internal const string NIF_NORMALIZADO = "REPLACE(REPLACE(REPLACE(UPPER(p.[CIF/NIF]), '-', ''), ' ', ''), '.', '')";

        /// <summary>
        /// El correo del contacto sin saltos de línea, tabuladores ni espacios a los lados. La columna es char (rellena de espacios) y el
        /// parámetro nvarchar: con LIKE los espacios del final SÍ cuentan, así que sin el RTRIM «%@dominio» nunca casaba; y hay contactos con
        /// un salto de línea pegado, que ni el igual ni el RTRIM quitan.
        /// </summary>
        internal const string CORREO_NORMALIZADO =
            "LTRIM(RTRIM(REPLACE(REPLACE(REPLACE(pc.[CorreoElectrónico], CHAR(13), ''), CHAR(10), ''), CHAR(9), '')))";

        /// <summary>NºDocumentoProv sin los separadores - / . _ ni espacios (lo mismo que ReglaFacturaCorreo.ClaveNumero).</summary>
        internal const string NUMERO_NORMALIZADO =
            "REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(UPPER(RTRIM({0}.[NºDocumentoProv])), '-', ''), '/', ''), '.', ''), '_', ''), ' ', '')";

        internal const string SQL_CONTACTOS = @"
SELECT RTRIM(pc.Empresa) AS Empresa, RTRIM(pc.[NºProveedor]) AS Proveedor, " + CORREO_NORMALIZADO + @" AS Correo
FROM dbo.PersonasContactoProveedor pc WITH (NOLOCK)
WHERE pc.Empresa IN (@empresa, @espejo) AND pc.[CorreoElectrónico] LIKE '%@%' AND ({0})";

        /// <summary>
        /// 16/12/26: el total de la factura de compra registrada: SUM(Importe) de sus apuntes de factura (TipoApunte 1) en ExtractoProveedor
        /// (fuente comprobada por Carlos; un abono, en negativo). Null si no hay apunte.
        /// </summary>
        internal const string TOTAL_REGISTRADO = @"(SELECT CAST(SUM(e.Importe) AS decimal(19, 4)) FROM dbo.ExtractoProveedor e WITH (NOLOCK)
         WHERE e.Empresa = f.Empresa AND e.[Número] = f.[NºProveedor] AND e.[NºDocumento] = f.[Número] AND e.TipoApunte = '1')";

        /// <summary>{0} = proveedores, {1} = claves del número sin separadores (ReglaFacturaCorreo.ClavesNumero): «F1/260765» casa con «F1-260765».</summary>
        internal static readonly string SQL_REGISTRADOS = @"
SELECT RTRIM(f.Empresa) AS Empresa, RTRIM(f.[NºProveedor]) AS Proveedor, RTRIM(f.[NºDocumentoProv]) AS NumeroDocumentoProv, RTRIM(f.[Número]) AS Factura, CAST(NULL AS int) AS Pedido,
       " + TOTAL_REGISTRADO + @" AS Total
FROM dbo.CabFacturaCmp f WITH (NOLOCK)
WHERE f.Empresa IN (@empresa, @espejo) AND f.[NºProveedor] IN ({0}) AND " + string.Format(NUMERO_NORMALIZADO, "f") + @" IN ({1})
UNION ALL
SELECT RTRIM(c.Empresa), RTRIM(c.[NºProveedor]), RTRIM(c.[NºDocumentoProv]), CAST(NULL AS varchar(10)), c.[Número], CAST(NULL AS decimal(19, 4))
FROM dbo.CabPedidoCmp c WITH (NOLOCK)
WHERE c.Empresa IN (@empresa, @espejo) AND c.[NºProveedor] IN ({0}) AND " + string.Format(NUMERO_NORMALIZADO, "c") + @" IN ({1})";

        /// <summary>Pedidos con líneas sin facturar (Estado -1, 1 o 2) de esos proveedores: total y base de esas líneas.</summary>
        internal const string SQL_PENDIENTES = @"
SELECT RTRIM(l.Empresa) AS Empresa, l.[Número] AS Pedido, RTRIM(MAX(l.[NºProveedor])) AS Proveedor, SUM(l.Total) AS Total, SUM(l.BaseImponible) AS BaseImponible
FROM dbo.LinPedidoCmp l WITH (NOLOCK)
WHERE l.Empresa IN (@empresa, @espejo) AND l.[NºProveedor] IN ({0}) AND l.Estado IN (-1, 1, 2)
GROUP BY l.Empresa, l.[Número]";

        internal const string SQL_HUELLAS = @"
IF OBJECT_ID(N'dbo.PedidosCompraAdjuntos', N'U') IS NOT NULL
    SELECT DISTINCT RTRIM(Huella) FROM dbo.PedidosCompraAdjuntos WITH (NOLOCK) WHERE Huella IN ({0})
ELSE
    SELECT CAST(NULL AS varchar(64)) WHERE 1 = 0";

        public bool ExisteTabla()
        {
            try
            {
                using (var db = new NVEntities())
                {
                    return db.Database.SqlQuery<bool>(SQL_EXISTE_TABLA).Single();
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        public HashSet<string> ClavesGuardadas(DateTime desde)
        {
            using (var db = new NVEntities())
            {
                return new HashSet<string>(db.Database.SqlQuery<string>(SQL_CLAVES, new SqlParameter("@desde", desde)).ToList(), StringComparer.Ordinal);
            }
        }

        public bool Guardar(FilaFacturaCorreoSombra f)
        {
            using (var db = new NVEntities())
            {
                try
                {
                    return db.Database.SqlQuery<bool>(SQL_GUARDAR,
                        P("@MensajeId", f.MensajeId), P("@Recibido", f.Recibido), P("@Remitente", f.Remitente), P("@Asunto", f.Asunto),
                        P("@NombreAdjunto", f.NombreAdjunto), P("@TipoAdjunto", f.TipoAdjunto), P("@Tamano", f.Tamano), P("@Huella", f.Huella),
                        P("@Certeza", f.Certeza), P("@TipoDocumento", f.TipoDocumento), P("@Empresa", f.Empresa), P("@Proveedor", f.Proveedor),
                        P("@NombreProveedor", f.NombreProveedor), P("@PorQueProveedor", f.PorQueProveedor), P("@NumeroFactura", f.NumeroFactura),
                        P("@FechaFactura", f.FechaFactura), P("@BaseImponible", f.BaseImponible), P("@ImporteIva", f.ImporteIva), P("@Total", f.Total),
                        P("@PedidoCompra", f.PedidoCompra), P("@FacturaRegistrada", f.FacturaRegistrada), P("@Candidatos", f.Candidatos),
                        P("@Motivos", f.Motivos)).Single();
                }
                catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
                {
                    return false;
                }
            }
        }

        public List<FilaFacturaCorreoSombra> Leer(DateTime desde, int maximo)
        {
            using (var db = new NVEntities())
            {
                return db.Database.SqlQuery<FilaFacturaCorreoSombra>(SQL_LEER, new SqlParameter("@desde", desde), new SqlParameter("@maximo", maximo)).ToList();
            }
        }

        public DatosFacturasCorreo LeerDatos(PeticionDatosFacturasCorreo peticion)
        {
            var datos = new DatosFacturasCorreo();
            peticion = peticion ?? new PeticionDatosFacturasCorreo();
            using (var db = new NVEntities())
            {
                foreach (string nif in db.Database.SqlQuery<string>(SQL_NIFS_PROPIOS).ToList())
                {
                    string n = ReglaFacturaCorreo.NormalizarNif(nif);
                    if (n != null)
                    {
                        _ = datos.NifsPropios.Add(n);
                    }
                }

                var parametros = new List<SqlParameter>();
                var condiciones = new List<string>();
                List<string> nifs = Limitar(peticion.Nifs.SelectMany(n => new[] { n, "ES" + n }));
                if (nifs.Count > 0)
                {
                    condiciones.Add(NIF_NORMALIZADO + " IN (" + Lista("n", nifs, parametros) + ")");
                }
                List<string> direcciones = Limitar(peticion.Direcciones);
                List<string> dominios = Limitar(peticion.Dominios);
                var condicionesContacto = new List<string>();
                if (direcciones.Count > 0)
                {
                    condicionesContacto.Add(CORREO_NORMALIZADO + " IN (" + Lista("c", direcciones, parametros) + ")");
                }
                for (int i = 0; i < dominios.Count; i++)
                {
                    parametros.Add(new SqlParameter("@d" + i, "%@" + dominios[i]));
                    parametros.Add(new SqlParameter("@w" + i, "%" + dominios[i] + "%"));
                    condicionesContacto.Add($"{CORREO_NORMALIZADO} LIKE @d{i}");
                    condiciones.Add($"p.Web LIKE @w{i}");
                }
                if (condicionesContacto.Count > 0)
                {
                    condiciones.Add("p.[Número] IN (SELECT pc.[NºProveedor] FROM dbo.PersonasContactoProveedor pc WITH (NOLOCK) " +
                        "WHERE pc.Empresa = p.Empresa AND (" + string.Join(" OR ", condicionesContacto) + "))");
                }
                if (condiciones.Count > 0)
                {
                    datos.Proveedores = db.Database.SqlQuery<ProveedorFacturaCorreo>(string.Format(SQL_PROVEEDORES, string.Join(" OR ", condiciones)),
                        ConEmpresas(parametros).ToArray()).ToList();
                }

                List<string> proveedores = datos.Proveedores.Select(p => p.Proveedor).Where(p => !string.IsNullOrEmpty(p)).Distinct().Take(MAXIMO_VALORES_IN).ToList();
                if (proveedores.Count > 0)
                {
                    var pProv = new List<SqlParameter>();
                    string listaProv = Lista("p", proveedores, pProv);
                    datos.Contactos = db.Database.SqlQuery<ContactoProveedorFacturaCorreo>(
                        string.Format(SQL_CONTACTOS, "pc.[NºProveedor] IN (" + listaProv + ")"), ConEmpresas(Copiar(pProv)).ToArray()).ToList();
                    datos.PedidosPendientes = db.Database.SqlQuery<PedidoPendienteFacturarCorreo>(
                        string.Format(SQL_PENDIENTES, listaProv), ConEmpresas(Copiar(pProv)).ToArray()).ToList();
                    List<string> numeros = Limitar(peticion.Numeros.SelectMany(ReglaFacturaCorreo.ClavesNumero));
                    if (numeros.Count > 0)
                    {
                        List<SqlParameter> pReg = Copiar(pProv);
                        string listaNumeros = Lista("x", numeros, pReg);
                        datos.Registrados = db.Database.SqlQuery<DocumentoRegistradoCorreo>(
                            string.Format(SQL_REGISTRADOS, listaProv, listaNumeros), ConEmpresas(pReg).ToArray()).ToList();
                    }
                }

                List<string> huellas = Limitar(peticion.Huellas);
                if (huellas.Count > 0)
                {
                    var pHuellas = new List<SqlParameter>();
                    string lista = Lista("h", huellas, pHuellas);
                    foreach (string h in db.Database.SqlQuery<string>(string.Format(SQL_HUELLAS, lista), pHuellas.ToArray()).ToList())
                    {
                        if (!string.IsNullOrEmpty(h))
                        {
                            _ = datos.HuellasExistentes.Add(h.Trim());
                        }
                    }
                }
            }
            return datos;
        }

        private static List<string> Limitar(IEnumerable<string> valores) =>
            (valores ?? Enumerable.Empty<string>()).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(MAXIMO_VALORES_IN).ToList();

        /// <summary>«@n0, @n1…» y sus parámetros.</summary>
        internal static string Lista(string prefijo, List<string> valores, List<SqlParameter> parametros)
        {
            var nombres = new List<string>();
            for (int i = 0; i < valores.Count; i++)
            {
                string nombre = "@" + prefijo + i;
                nombres.Add(nombre);
                parametros.Add(new SqlParameter(nombre, valores[i]));
            }
            return string.Join(", ", nombres);
        }

        private static List<SqlParameter> Copiar(List<SqlParameter> origen) =>
            origen.Select(x => new SqlParameter(x.ParameterName, x.Value)).ToList();

        private static List<SqlParameter> ConEmpresas(List<SqlParameter> parametros)
        {
            var lista = new List<SqlParameter>(parametros)
            {
                new SqlParameter("@empresa", Constantes.Empresas.EMPRESA_POR_DEFECTO),
                new SqlParameter("@espejo", Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO)
            };
            return lista;
        }

        private static SqlParameter P(string nombre, object valor) => new SqlParameter(nombre, valor ?? DBNull.Value);
    }
}
