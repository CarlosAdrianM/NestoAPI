using NestoAPI.Infraestructure.Calidad.PedidoPerfecto;
using NestoAPI.Infraestructure.Calidad.Reclamaciones;
using NestoAPI.Infraestructure.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.Common;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Calidad.Almacen
{
    public interface ILectorCalidadAlmacen
    {
        /// <summary>Los pickings de <paramref name="empresa"/> cuya primera lectura del recorrido en Ariadna cae en [<paramref name="desde"/>, <paramref name="hasta"/>).</summary>
        LecturaCalidadAlmacen Leer(string empresa, DateTime desde, DateTime hasta);
    }

    /// <summary>
    /// NestoAPI#914 (corte 2): SOLO LECTURA (READ UNCOMMITTED / NOLOCK), por tandas de un mes, como el lector del pedido perfecto. Cada tanda
    /// es UNA ida con varios resultados sobre la tabla temporal #k (los pickings cuya primera lectura del recorrido cae en la tanda): se
    /// parte de dbo.PreparacionEscaneos por IX_PreparacionEscaneos_Fecha (Empresa, Fase, FechaEscaneo) y de ahí todo va por clave (picking:
    /// IX_PreparacionEscaneos_Origen y LinPedidoVta por Empresa + Picking; rectificativas por factura y línea). Nada recorre LinPedidoVta ni
    /// ExtractoProducto por fechas. Sin TRY_CONVERT, STRING_SPLIT, STRING_AGG ni OFFSET/FETCH (la BD no los tiene). Las tablas fuera del
    /// EDMX que no son imprescindibles (PreparacionSalidasTerminadas, LecturasNoCasadasAlmacen) son opcionales (OBJECT_ID).
    /// </summary>
    public class LectorCalidadAlmacenSql : ILectorCalidadAlmacen
    {
        internal const string NOMBRE_APLICACION = "NestoAPI (calidad almacén #914)";
        internal const int TIMEOUT_SEGUNDOS = 180;
        internal const string SQL_TABLAS = @"
SELECT CAST(CASE WHEN OBJECT_ID('dbo.PreparacionEscaneos', 'U') IS NULL THEN 0 ELSE 1 END AS bit) AS Escaneos,
       CAST(CASE WHEN OBJECT_ID('dbo.PreparacionSalidasTerminadas', 'U') IS NULL THEN 0 ELSE 1 END AS bit) AS Terminadas,
       CAST(CASE WHEN OBJECT_ID('dbo.LecturasNoCasadasAlmacen', 'U') IS NULL THEN 0 ELSE 1 END AS bit) AS NoCasadas,
       CAST(CASE WHEN OBJECT_ID('dbo.CalidadEventos', 'U') IS NULL THEN 0 ELSE 1 END AS bit) AS Eventos,
       CAST(CASE WHEN COL_LENGTH('dbo.PreparacionEscaneos', 'Hueco') IS NULL THEN 0 ELSE 1 END AS bit) AS Hueco";

        /// <summary>
        /// NestoAPI#914 (con la columna Hueco, Scripts/Issue914c): (1) las faltas netas del recorrido de los pickings de la tanda por producto, hueco
        /// (el de la columna o, si no, el Motivo de la falta) y usuario; (2) las cogidas con hueco de esos productos en cualquier salida, desde el
        /// principio de la tanda hasta <see cref="ReglaFaltaQueSiEstaba.HORAS"/> horas después del final (por IX_PreparacionEscaneos_Fecha);
        /// (3) la primera lectura del recorrido con hueco de la tanda.
        /// </summary>
        internal static readonly string SQL_HUECO = @"
IF OBJECT_ID('tempdb..#fh') IS NOT NULL DROP TABLE #fh;
SELECT e.NumeroOrigen AS Picking, RTRIM(e.Producto) AS Producto, ISNULL(NULLIF(RTRIM(e.Hueco), ''), RTRIM(e.Motivo)) AS Hueco, RTRIM(e.Usuario) AS Usuario,
       CAST(SUM(e.Cantidad) AS int) AS Faltas, MAX(CASE WHEN e.Cantidad > 0 THEN e.FechaEscaneo END) AS Fecha
INTO #fh
FROM #k k
INNER JOIN dbo.PreparacionEscaneos e WITH (NOLOCK) ON e.Empresa = @empresa AND e.TipoOrigen = 'PICK' AND e.NumeroOrigen = k.Picking AND e.Fase = 'PICK'
WHERE e.Metodo = 'FALTA'
GROUP BY e.NumeroOrigen, e.Producto, ISNULL(NULLIF(RTRIM(e.Hueco), ''), RTRIM(e.Motivo)), e.Usuario
HAVING SUM(e.Cantidad) > 0;
SELECT f.Picking, f.Producto, f.Hueco, f.Usuario, f.Faltas, f.Fecha FROM #fh f;
SELECT RTRIM(e.TipoOrigen) AS TipoOrigen, e.NumeroOrigen, RTRIM(e.Producto) AS Producto, RTRIM(e.Hueco) AS Hueco, RTRIM(e.Usuario) AS Usuario,
       e.FechaEscaneo, CAST(e.Cantidad AS int) AS Cantidad
FROM dbo.PreparacionEscaneos e WITH (NOLOCK)
WHERE e.Empresa = @empresa AND e.Fase = 'PICK' AND e.FechaEscaneo >= @desde AND e.FechaEscaneo < DATEADD(hour, " + ReglaFaltaQueSiEstaba.HORAS + @", @hasta)
  AND e.Metodo <> 'FALTA' AND e.Cantidad > 0 AND e.Hueco IS NOT NULL
  AND EXISTS (SELECT 1 FROM #fh f WHERE f.Producto = RTRIM(e.Producto));
SELECT MIN(e.FechaEscaneo) FROM dbo.PreparacionEscaneos e WITH (NOLOCK)
WHERE e.Empresa = @empresa AND e.Fase = 'PICK' AND e.FechaEscaneo >= @desde AND e.FechaEscaneo < @hasta AND e.Hueco IS NOT NULL;
DROP TABLE #fh;
";

        /// <summary>
        /// NestoAPI#914 (27/11/26): las etiquetas del packing impresas con el packing incompleto (evento EtiquetaConPackingIncompleto), por
        /// empaquetador, con la fecha del evento en el periodo (IX (Tipo, Fecha) de dbo.CalidadEventos). Y desde cuándo hay rastro.
        /// </summary>
        internal const string SQL_ETIQUETAS_PACKING_INCOMPLETO = @"
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
SELECT RTRIM(e.Usuario) AS Usuario, COUNT(*) AS Etiquetas,
       SUM(CASE WHEN e.Detalle LIKE N'%""Modo"":""Confirmado""%' THEN 1 ELSE 0 END) AS Confirmadas,
       SUM(CASE WHEN e.Detalle LIKE N'%""Modo"":""SinAviso""%' THEN 1 ELSE 0 END) AS SinAviso
FROM dbo.CalidadEventos e WITH (NOLOCK)
WHERE e.Tipo = @tipo AND e.Fecha >= @desde AND e.Fecha < @hasta AND e.Empresa = @empresa
GROUP BY e.Usuario;
SELECT MIN(e.Fecha) FROM dbo.CalidadEventos e WITH (NOLOCK) WHERE e.Tipo = @tipo;";

        /// <summary>
        /// NestoAPI#914 (30/11/26): las lecturas de más detectadas al subir (evento LecturaDeMas), con la fecha del evento en el periodo (IX (Tipo,
        /// Fecha)): quién subió tarde y el detalle (las unidades se leen del JSON aquí). Y desde cuándo hay rastro.
        /// </summary>
        internal const string SQL_LECTURAS_DE_MAS = @"
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
SELECT RTRIM(e.Usuario) AS Usuario, e.Detalle
FROM dbo.CalidadEventos e WITH (NOLOCK)
WHERE e.Tipo = @tipo AND e.Fecha >= @desde AND e.Fecha < @hasta AND e.Empresa = @empresa;
SELECT MIN(e.Fecha) FROM dbo.CalidadEventos e WITH (NOLOCK) WHERE e.Tipo = @tipo;";

        /// <summary>Desde cuándo hay rastro (primera lectura del recorrido, del packing y primera lectura que no casa). {0}: la de no casadas o NULL.</summary>
        internal const string SQL_DESDE = @"
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
SELECT (SELECT TOP 1 e.FechaEscaneo FROM dbo.PreparacionEscaneos e WITH (NOLOCK)
        WHERE e.Empresa = @empresa AND e.Fase = 'PICK' AND e.TipoOrigen = 'PICK' ORDER BY e.FechaEscaneo) AS PrimeraPicking,
       (SELECT TOP 1 e.FechaEscaneo FROM dbo.PreparacionEscaneos e WITH (NOLOCK)
        WHERE e.Empresa = @empresa AND e.Fase = 'PACK' AND e.TipoOrigen = 'PICK' ORDER BY e.FechaEscaneo) AS PrimeraPacking,
       {0} AS PrimeraNoCasada;";
        internal const string SQL_DESDE_NO_CASADAS = "(SELECT TOP 1 n.FechaLectura FROM dbo.LecturasNoCasadasAlmacen n WITH (NOLOCK) WHERE n.Empresa = @empresa ORDER BY n.FechaLectura)";
        internal const string SQL_FECHA_NULA = "CAST(NULL AS datetime)";

        /// <summary>
        /// Los pickings de la tanda en #k: los que tienen alguna lectura del recorrido en la tanda (#c, por fecha) y cuya PRIMERA lectura cae
        /// dentro (así cada picking va a una sola tanda). Las líneas de producto de esos pickings en #l (lo que se recoge, sin ficticios).
        /// </summary>
        internal const string SQL_UNIVERSO = @"
SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
IF OBJECT_ID('tempdb..#c') IS NOT NULL DROP TABLE #c;
IF OBJECT_ID('tempdb..#k') IS NOT NULL DROP TABLE #k;
IF OBJECT_ID('tempdb..#l') IS NOT NULL DROP TABLE #l;
SELECT DISTINCT e.NumeroOrigen AS Picking
INTO #c
FROM dbo.PreparacionEscaneos e WITH (NOLOCK)
WHERE e.Empresa = @empresa AND e.Fase = 'PICK' AND e.FechaEscaneo >= @desde AND e.FechaEscaneo < @hasta AND e.TipoOrigen = 'PICK';
SELECT c.Picking, MIN(e.FechaEscaneo) AS Fecha
INTO #k
FROM #c c
INNER JOIN dbo.PreparacionEscaneos e WITH (NOLOCK) ON e.Empresa = @empresa AND e.TipoOrigen = 'PICK' AND e.NumeroOrigen = c.Picking AND e.Fase = 'PICK'
GROUP BY c.Picking
HAVING MIN(e.FechaEscaneo) >= @desde;
CREATE CLUSTERED INDEX IX_k ON #k (Picking);
SELECT l.Empresa, l.Picking, l.[Número] AS Pedido, l.[Nº Orden] AS Linea, l.Producto,
       CAST(ISNULL(l.Cantidad, 0) - ISNULL(l.Recoger, 0) AS int) AS Cantidad, CAST(l.Estado AS smallint) AS Estado,
       NULLIF(RTRIM(l.[Nº Factura]), '') AS Factura, l.[Almacén] AS Almacen, l.[Nº Cliente] AS Cliente, l.Contacto
INTO #l
FROM #k k
INNER JOIN LinPedidoVta l WITH (NOLOCK) ON l.Empresa = @empresa AND l.Picking = k.Picking
LEFT JOIN Productos p WITH (NOLOCK) ON p.Empresa = l.Empresa AND p.[Número] = l.Producto
WHERE l.TipoLinea = 1 AND ISNULL(p.Ficticio, 0) = 0 AND ISNULL(l.Cantidad, 0) - ISNULL(l.Recoger, 0) > 0;
";

        /// <summary>Resultado 1: los pickings. {0}: quién lo terminó y cuándo (o NULL sin la tabla).</summary>
        internal const string SQL_PICKINGS = @"
SELECT k.Picking, k.Fecha, {0}
FROM #k k
ORDER BY k.Picking;
";
        internal const string SQL_TERMINADA = @"(SELECT TOP 1 RTRIM(t.Usuario) FROM dbo.PreparacionSalidasTerminadas t WITH (NOLOCK)
         WHERE t.Empresa = @empresa AND t.TipoOrigen = 'PICK' AND t.NumeroOrigen = k.Picking) AS TerminadoPor,
       (SELECT TOP 1 t.Fecha FROM dbo.PreparacionSalidasTerminadas t WITH (NOLOCK)
         WHERE t.Empresa = @empresa AND t.TipoOrigen = 'PICK' AND t.NumeroOrigen = k.Picking) AS TerminadoEl";
        internal const string SQL_SIN_TERMINADA = "CAST(NULL AS varchar(50)) AS TerminadoPor, CAST(NULL AS datetime) AS TerminadoEl";

        /// <summary>Resultados 2-4: lecturas del recorrido (por picking, producto y usuario), del packing (por picking, pedido, producto y usuario) y líneas con lo rectificado.</summary>
        internal const string SQL_LECTURAS_Y_LINEAS = @"
SELECT e.NumeroOrigen AS Picking, RTRIM(e.Producto) AS Producto, RTRIM(e.Usuario) AS Usuario,
       CAST(SUM(CASE WHEN e.Metodo <> 'FALTA' THEN e.Cantidad ELSE 0 END) AS int) AS Cogidas,
       CAST(SUM(CASE WHEN e.Metodo = 'FALTA' THEN e.Cantidad ELSE 0 END) AS int) AS Faltas,
       MAX(e.FechaEscaneo) AS Ultima
FROM #k k
INNER JOIN dbo.PreparacionEscaneos e WITH (NOLOCK) ON e.Empresa = @empresa AND e.TipoOrigen = 'PICK' AND e.NumeroOrigen = k.Picking AND e.Fase = 'PICK'
GROUP BY e.NumeroOrigen, e.Producto, e.Usuario;
SELECT e.NumeroOrigen AS Picking, e.Pedido, RTRIM(e.Producto) AS Producto, RTRIM(e.Usuario) AS Usuario,
       CAST(SUM(CASE WHEN e.Metodo <> 'FALTA' THEN e.Cantidad ELSE 0 END) AS int) AS Metidas,
       CAST(SUM(CASE WHEN e.Metodo = 'FALTA' THEN e.Cantidad ELSE 0 END) AS int) AS Faltas
FROM #k k
INNER JOIN dbo.PreparacionEscaneos e WITH (NOLOCK) ON e.Empresa = @empresa AND e.TipoOrigen = 'PICK' AND e.NumeroOrigen = k.Picking AND e.Fase = 'PACK'
WHERE e.Pedido IS NOT NULL
GROUP BY e.NumeroOrigen, e.Pedido, e.Producto, e.Usuario;
SELECT l.Picking, l.Pedido, l.Linea, RTRIM(l.Producto) AS Producto, l.Cantidad, l.Estado, l.Factura, RTRIM(l.Almacen) AS Almacen,
       RTRIM(ISNULL(l.Cliente, '')) AS Cliente, RTRIM(ISNULL(l.Contacto, '')) AS Contacto,
       CAST(ISNULL((SELECT SUM(ABS(x.CantidadRectificada)) FROM LinFacturaVtaRectificacion x WITH (NOLOCK)
                    WHERE x.Empresa = l.Empresa AND x.FacturaOriginalNumero = l.Factura AND x.FacturaOriginalLinea = l.Linea
                      AND x.NumeroFactura <> l.Factura), 0) AS decimal(18, 2)) AS Rectificadas
FROM #l l;
";

        /// <summary>
        /// Resultado 5 (con la tabla): lecturas que no casan de esos pickings, por usuario y pantalla (por fecha: IX_LecturasNoCasadasAlmacen_Fecha;
        /// se apuntan mientras se recorre o se empaqueta, así que se buscan hasta 7 días después del final de la tanda).
        /// </summary>
        internal const string SQL_NO_CASADAS = @"
SELECT n.NumeroOrigen AS Picking, RTRIM(n.Usuario) AS Usuario, RTRIM(ISNULL(n.Pantalla, '')) AS Pantalla, COUNT(*) AS Lecturas
FROM dbo.LecturasNoCasadasAlmacen n WITH (NOLOCK)
INNER JOIN #k k ON k.Picking = n.NumeroOrigen
WHERE n.Empresa = @empresa AND n.FechaLectura >= @desde AND n.FechaLectura < DATEADD(day, 7, @hasta) AND n.TipoOrigen = 'PICK'
GROUP BY n.NumeroOrigen, n.Usuario, n.Pantalla;
";

        /// <summary>
        /// Resultado 6: los pickings del rango de números de la tanda que no tienen NINGUNA lectura del recorrido (hechos en papel). Por
        /// Empresa + Picking (rango). Estimación: los números de picking son correlativos.
        /// </summary>
        internal const string SQL_SIN_LECTURAS = @"
DECLARE @min int, @max int;
SELECT @min = MIN(Picking), @max = MAX(Picking) FROM #k;
SELECT l.Picking, COUNT(DISTINCT l.[Número]) AS Pedidos, COUNT(*) AS Lineas, MAX(RTRIM(l.[Almacén])) AS Almacen
FROM LinPedidoVta l WITH (NOLOCK)
WHERE l.Empresa = @empresa AND l.Picking BETWEEN @min AND @max AND l.TipoLinea = 1
  AND NOT EXISTS (SELECT 1 FROM dbo.PreparacionEscaneos e WITH (NOLOCK)
                  WHERE e.Empresa = @empresa AND e.TipoOrigen = 'PICK' AND e.NumeroOrigen = l.Picking AND e.Fase = 'PICK')
GROUP BY l.Picking;
";

        /// <summary>
        /// Resultados 7-10: el error de envío reclamado de las líneas de #l (Carlos 27/11/26), con la lectura común
        /// (<see cref="LectorReclamacionesEnvioSql.SQL_RECLAMACIONES"/>, la misma que el pedido perfecto).
        /// </summary>
        internal static readonly string SQL_RECLAMACIONES = @"
IF OBJECT_ID('tempdb..#s0') IS NOT NULL DROP TABLE #s0;
SELECT DISTINCT l.Empresa, l.Pedido, l.Linea INTO #s0 FROM #l l;
" + LectorReclamacionesEnvioSql.SQL_RECLAMACIONES + @"
DROP TABLE #s0;
";

        internal const string SQL_FIN_LOTE = @"
DROP TABLE #l;
DROP TABLE #k;
DROP TABLE #c;";

        private readonly string cadenaConexion;

        public LectorCalidadAlmacenSql(string cadenaConexion)
        {
            if (string.IsNullOrWhiteSpace(cadenaConexion))
            {
                throw new ArgumentNullException(nameof(cadenaConexion));
            }
            this.cadenaConexion = RepositorioSombraModoServicioSql.SinAlistar(cadenaConexion);
        }

        public static LectorCalidadAlmacenSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new LectorCalidadAlmacenSql(new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = NOMBRE_APLICACION }.ConnectionString);
        }

        /// <summary>El lote de una tanda con las tablas opcionales que haya (público para poder lanzarlo a mano).</summary>
        public static string Lote(bool terminadas, bool noCasadas, bool hueco = false) =>
            SQL_UNIVERSO
            + string.Format(CultureInfo.InvariantCulture, SQL_PICKINGS, terminadas ? SQL_TERMINADA : SQL_SIN_TERMINADA)
            + SQL_LECTURAS_Y_LINEAS
            + (noCasadas ? SQL_NO_CASADAS : string.Empty)
            + SQL_SIN_LECTURAS
            + SQL_RECLAMACIONES
            + (hueco ? SQL_HUECO : string.Empty)
            + SQL_FIN_LOTE;

        public LecturaCalidadAlmacen Leer(string empresa, DateTime desde, DateTime hasta)
        {
            var lectura = new LecturaCalidadAlmacen();
            using (var conexion = new SqlConnection(cadenaConexion))
            {
                conexion.Open();
                bool escaneos, terminadas, noCasadas, eventos, hueco;
                using (var comando = new SqlCommand(SQL_TABLAS, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    _ = r.Read();
                    escaneos = r.GetBoolean(0);
                    terminadas = r.GetBoolean(1);
                    noCasadas = r.GetBoolean(2);
                    eventos = r.GetBoolean(3);
                    hueco = r.GetBoolean(4);
                }
                lectura.HayColumnaHueco = escaneos && hueco;
                if (!eventos)
                {
                    lectura.TablasQueFaltan.Add("dbo.CalidadEventos");
                }
                else
                {
                    using (var comando = new SqlCommand(SQL_ETIQUETAS_PACKING_INCOMPLETO, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
                    {
                        comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                        comando.Parameters.Add("@tipo", SqlDbType.VarChar, 40).Value = TiposEventoCalidad.ETIQUETA_CON_PACKING_INCOMPLETO;
                        comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
                        comando.Parameters.Add("@hasta", SqlDbType.DateTime).Value = hasta;
                        using (SqlDataReader r = comando.ExecuteReader())
                        {
                            LeerEtiquetasPackingIncompleto(r, lectura);
                        }
                    }
                    using (var comando = new SqlCommand(SQL_LECTURAS_DE_MAS, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
                    {
                        comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                        comando.Parameters.Add("@tipo", SqlDbType.VarChar, 40).Value = TiposEventoCalidad.LECTURA_DE_MAS;
                        comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
                        comando.Parameters.Add("@hasta", SqlDbType.DateTime).Value = hasta;
                        using (SqlDataReader r = comando.ExecuteReader())
                        {
                            LeerLecturasDeMas(r, lectura);
                        }
                    }
                }
                if (!terminadas)
                {
                    lectura.TablasQueFaltan.Add("dbo.PreparacionSalidasTerminadas");
                }
                if (!noCasadas)
                {
                    lectura.TablasQueFaltan.Add("dbo.LecturasNoCasadasAlmacen");
                }
                if (!escaneos)
                {
                    // Sin las lecturas de Ariadna no hay preparador: nada que leer
                    lectura.TablasQueFaltan.Insert(0, "dbo.PreparacionEscaneos");
                    return lectura;
                }

                using (var comando = new SqlCommand(string.Format(CultureInfo.InvariantCulture, SQL_DESDE, noCasadas ? SQL_DESDE_NO_CASADAS : SQL_FECHA_NULA), conexion)
                { CommandTimeout = TIMEOUT_SEGUNDOS })
                {
                    comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                    using (SqlDataReader r = comando.ExecuteReader())
                    {
                        if (r.Read())
                        {
                            lectura.PrimeraLecturaPicking = FechaNula(r, 0);
                            lectura.PrimeraLecturaPacking = FechaNula(r, 1);
                            lectura.PrimeraNoCasada = FechaNula(r, 2);
                        }
                    }
                }

                lectura.DiasReclamacionEnvio = LectorReclamacionesEnvioSql.LeerDias(conexion, empresa);
                string lote = Lote(terminadas, noCasadas, lectura.HayColumnaHueco);
                foreach (Tuple<DateTime, DateTime> tanda in LectorPedidoPerfectoSql.Tandas(desde, hasta))
                {
                    using (var comando = new SqlCommand(lote, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
                    {
                        comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                        comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = tanda.Item1;
                        comando.Parameters.Add("@hasta", SqlDbType.DateTime).Value = tanda.Item2;
                        comando.Parameters.Add("@diasReclamacion", SqlDbType.Int).Value = lectura.DiasReclamacionEnvio;
                        using (SqlDataReader r = comando.ExecuteReader())
                        {
                            LeerTanda(r, noCasadas, lectura, lectura.HayColumnaHueco);
                        }
                    }
                }
            }
            // Un picking en papel puede caer en el rango de números de dos tandas: una vez
            lectura.PickingsSinLecturas = lectura.PickingsSinLecturas.GroupBy(p => p.Picking).Select(g => g.First()).OrderBy(p => p.Picking).ToList();
            return lectura;
        }

        /// <summary>Los resultados de una tanda, en el orden del lote (público para los tests con resultados simulados).</summary>
        public static void LeerTanda(DbDataReader r, bool noCasadas, LecturaCalidadAlmacen lectura, bool hueco = false)
        {
            // 1. Pickings
            while (r.Read())
            {
                lectura.Pickings.Add(new PickingCalidadAlmacen
                {
                    Picking = Entero(r, 0),
                    Fecha = r.GetDateTime(1),
                    TerminadoPor = Texto(r, 2),
                    TerminadoEl = FechaNula(r, 3)
                });
            }
            // 2. Lecturas del recorrido
            _ = r.NextResult();
            while (r.Read())
            {
                lectura.LecturasPicking.Add(new LecturaPickingCalidadAlmacen
                {
                    Picking = Entero(r, 0),
                    Producto = Texto(r, 1),
                    Usuario = Texto(r, 2),
                    Cogidas = Entero(r, 3),
                    Faltas = Entero(r, 4),
                    Ultima = FechaNula(r, 5) ?? DateTime.MinValue
                });
            }
            // 3. Lecturas del packing
            _ = r.NextResult();
            while (r.Read())
            {
                lectura.LecturasPacking.Add(new LecturaPackingCalidadAlmacen
                {
                    Picking = Entero(r, 0),
                    Pedido = Entero(r, 1),
                    Producto = Texto(r, 2),
                    Usuario = Texto(r, 3),
                    Metidas = Entero(r, 4),
                    Faltas = Entero(r, 5)
                });
            }
            // 4. Líneas
            _ = r.NextResult();
            while (r.Read())
            {
                lectura.Lineas.Add(new LineaPedidoCalidadAlmacen
                {
                    Picking = Entero(r, 0),
                    Pedido = Entero(r, 1),
                    Linea = Entero(r, 2),
                    Producto = Texto(r, 3),
                    Cantidad = Entero(r, 4),
                    Estado = r.IsDBNull(5) ? (short)0 : Convert.ToInt16(r.GetValue(5), CultureInfo.InvariantCulture),
                    Factura = Texto(r, 6),
                    Almacen = Texto(r, 7),
                    Cliente = Texto(r, 8),
                    Contacto = Texto(r, 9),
                    UnidadesRectificadas = r.IsDBNull(10) ? 0 : Convert.ToDecimal(r.GetValue(10), CultureInfo.InvariantCulture)
                });
            }
            // 5. Lecturas que no casan (con la tabla)
            if (noCasadas)
            {
                _ = r.NextResult();
                while (r.Read())
                {
                    lectura.NoCasadas.Add(new NoCasadasCalidadAlmacen
                    {
                        Picking = Entero(r, 0),
                        Usuario = Texto(r, 1),
                        Pantalla = Texto(r, 2),
                        Lecturas = Entero(r, 3)
                    });
                }
            }
            // 6. Pickings sin lecturas del recorrido
            _ = r.NextResult();
            while (r.Read())
            {
                lectura.PickingsSinLecturas.Add(new PickingSinLecturasAlmacen
                {
                    Picking = Entero(r, 0),
                    Pedidos = Entero(r, 1),
                    Lineas = Entero(r, 2),
                    Almacen = Texto(r, 3)
                });
            }
            // 7-10. Lo que pasó después de servir las líneas (si el lote lo trae)
            if (r.NextResult())
            {
                LectorReclamacionesEnvioSql.LeerResultados(r, lectura.Reclamaciones);
            }
            // 11-13. Con la columna Hueco: faltas con hueco, cogidas con hueco y la primera lectura con hueco
            if (hueco && r.NextResult())
            {
                LeerHueco(r, lectura);
            }
        }

        /// <summary>Los tres resultados de <see cref="SQL_HUECO"/>, con el lector YA en el primero (público para los tests).</summary>
        public static void LeerHueco(DbDataReader r, LecturaCalidadAlmacen lectura)
        {
            while (r.Read())
            {
                lectura.FaltasConHueco.Add(new FaltaConHuecoAlmacen
                {
                    Picking = Entero(r, 0),
                    Producto = Texto(r, 1),
                    Hueco = Texto(r, 2),
                    Usuario = Texto(r, 3),
                    Faltas = Entero(r, 4),
                    Fecha = FechaNula(r, 5) ?? DateTime.MinValue
                });
            }
            if (!r.NextResult())
            {
                return;
            }
            while (r.Read())
            {
                lectura.CogidasConHueco.Add(new CogidaConHuecoAlmacen
                {
                    TipoOrigen = Texto(r, 0),
                    NumeroOrigen = Entero(r, 1),
                    Producto = Texto(r, 2),
                    Hueco = Texto(r, 3),
                    Usuario = Texto(r, 4),
                    Fecha = FechaNula(r, 5) ?? DateTime.MinValue,
                    Cantidad = Entero(r, 6)
                });
            }
            if (r.NextResult() && r.Read())
            {
                DateTime? primera = FechaNula(r, 0);
                if (primera.HasValue && (!lectura.PrimeraLecturaConHueco.HasValue || primera.Value < lectura.PrimeraLecturaConHueco.Value))
                {
                    lectura.PrimeraLecturaConHueco = primera;
                }
            }
        }

        /// <summary>Los dos resultados de <see cref="SQL_ETIQUETAS_PACKING_INCOMPLETO"/> (público para los tests con resultados simulados).</summary>
        public static void LeerEtiquetasPackingIncompleto(DbDataReader r, LecturaCalidadAlmacen lectura)
        {
            while (r.Read())
            {
                lectura.EtiquetasPackingIncompleto.Add(new EtiquetasPackingIncompletoAlmacen
                {
                    Usuario = Texto(r, 0),
                    Etiquetas = Entero(r, 1),
                    Confirmadas = Entero(r, 2),
                    SinAviso = Entero(r, 3)
                });
            }
            if (r.NextResult() && r.Read())
            {
                lectura.PrimeraEtiquetaPackingIncompleto = FechaNula(r, 0);
            }
        }

        /// <summary>Los dos resultados de <see cref="SQL_LECTURAS_DE_MAS"/> (público para los tests con resultados simulados).</summary>
        public static void LeerLecturasDeMas(DbDataReader r, LecturaCalidadAlmacen lectura)
        {
            while (r.Read())
            {
                var evento = new LecturaDeMasEventoAlmacen { Usuario = Texto(r, 0), Unidades = 1 };
                string detalle = Texto(r, 1);
                if (detalle != null)
                {
                    try
                    {
                        Newtonsoft.Json.Linq.JObject json = Newtonsoft.Json.Linq.JObject.Parse(detalle);
                        evento.Unidades = Math.Max(1, (int?)json["Unidades"] ?? 1);
                        evento.LoHabiaCogido = (string)json["LoHabiaCogido"];
                        evento.Tipo = (string)json["Tipo"];
                    }
                    catch (Newtonsoft.Json.JsonException)
                    {
                        // Un detalle recortado (1.000) o raro: cuenta como una unidad
                    }
                }
                lectura.LecturasDeMas.Add(evento);
            }
            if (r.NextResult() && r.Read())
            {
                lectura.PrimeraLecturaDeMas = FechaNula(r, 0);
            }
        }

        private static int Entero(DbDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i), CultureInfo.InvariantCulture);

        private static string Texto(DbDataReader r, int i)
        {
            if (r.IsDBNull(i))
            {
                return null;
            }
            string texto = Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture)?.Trim();
            return string.IsNullOrEmpty(texto) ? null : texto;
        }

        private static DateTime? FechaNula(DbDataReader r, int i) => r.IsDBNull(i) ? (DateTime?)null : Convert.ToDateTime(r.GetValue(i), CultureInfo.InvariantCulture);
    }
}
