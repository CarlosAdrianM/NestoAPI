using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Club
{
    /// <summary>Un cambio en el registro del club (visto bueno, rechazo con excepción o excepción directa), aplicado en UNA transacción.</summary>
    public class CambioClub
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        /// <summary>La propuesta que se resuelve (null en una excepción directa).</summary>
        public int? PropuestaId { get; set; }
        /// <summary>Aprobada o Rechazada (con propuesta).</summary>
        public string EstadoPropuesta { get; set; }
        public string MotivoPropuesta { get; set; }
        /// <summary>El nivel que se esperaba encontrar (si el registro ha cambiado entretanto, no se aplica).</summary>
        public NivelClub NivelAnterior { get; set; }
        /// <summary>El nivel que queda (Ninguno = sale del club).</summary>
        public NivelClub NivelNuevo { get; set; }
        /// <summary>False: solo se resuelve la propuesta (rechazo de un alta o una subida).</summary>
        public bool CambiaMiembro { get; set; }
        public bool Excepcion { get; set; }
        public string MotivoExcepcion { get; set; }
        /// <summary>Si es excepción: el tope en % de su nivel (se comprueba dentro de la transacción).</summary>
        public decimal TopeExcepciones { get; set; }
        public string TipoHistorial { get; set; }
        public decimal? Compras12Meses { get; set; }
        public string Usuario { get; set; }
        public bool Ensayo { get; set; }
    }

    public class ResultadoCambioClub
    {
        public const string HECHO = "HECHO";
        public const string YA_RESUELTA = "YA_RESUELTA";
        public const string REGISTRO_CAMBIADO = "REGISTRO_CAMBIADO";
        public const string TOPE_EXCEPCIONES = "TOPE_EXCEPCIONES";

        public bool Hecho { get; set; }
        public string Codigo { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>NestoAPI#918: el acceso a las tablas del club (fuera del EDMX, <c>Scripts/Issue918_ClubOroPlatino.sql</c>). Sin las tablas, nunca lanza al leer.</summary>
    public interface IRepositorioClub
    {
        bool ExistenTablas();
        /// <summary>Las filas «(defecto)» de ParametrosUsuario cuyas claves empiezan por «Club.».</summary>
        Dictionary<string, string> LeerParametros(string empresa);
        /// <summary>LA CONSULTA PESADA (solo de noche): compras de 12 meses sin aparatos e impagados por ficha, con su ficha principal.</summary>
        List<CifraFichaClub> LeerCifras(string empresa, DateTime desdeCompras, DateTime desdeImpagados, DateTime hasta);
        int GuardarFoto(FotoClub foto, string usuario, int fotosQueSeGuardan);
        /// <summary>La última foto con sus filas, o null.</summary>
        FotoClub LeerUltimaFoto(string empresa);
        List<MiembroClub> LeerMiembros(string empresa);
        List<PropuestaClub> LeerPropuestas(string empresa, string estado, DateTime? desde);
        PropuestaClub LeerPropuesta(int id);
        void GuardarRevision(string empresa, ReglaPropuestasClub.PlanRevision plan, int? fotoId, string claveRastro, string usuario);
        bool HayRastro(string tabla, string clave);
        List<string> LeerRastros(string tabla, DateTime desde);
        void Apuntar(string tabla, string clave, string detalle, string usuario);
        /// <summary>El impagado sin liquidar más antiguo de esas fichas en los últimos <paramref name="desde"/> (null si no hay).</summary>
        DateTime? LeerImpagadoSinLiquidar(string empresa, IEnumerable<string> fichas, DateTime desde);
        ResultadoCambioClub AplicarCambio(CambioClub cambio);
        /// <summary>
        /// 14/12/26 (pantalla de Nesto): la población del contacto principal de unos clientes y el nombre de unos vendedores, en UNA ida
        /// por trozo de 500 (una por llamada en la práctica). Nunca por fila.
        /// </summary>
        DatosClientasClub LeerDatosClientas(string empresa, IReadOnlyCollection<string> clientes, IReadOnlyCollection<string> vendedores);
        /// <summary>
        /// 14/12/26: el desglose de compras e impagados de UNA clienta (sus fichas), con LAS MISMAS definiciones que la foto
        /// (<see cref="RepositorioClubSql.FILTRO_LINEAS_COMPRAS"/>, <see cref="RepositorioClubSql.NO_ES_APARATO"/> y
        /// <see cref="RepositorioClubSql.FILTRO_IMPAGADOS"/>), en una ida por el índice de cliente.
        /// </summary>
        DesgloseComprasClub LeerDesgloseCompras(string empresa, string cliente, IReadOnlyCollection<string> fichas, DateTime desdeCompras,
            DateTime desdeImpagados, DateTime hasta);
    }

    public class RepositorioClubSql : IRepositorioClub, ILectorComprasFamiliaClub
    {
        internal const string NOMBRE_APLICACION = "NestoAPI (club Oro y Platino #918)";
        internal const int TIMEOUT_SEGUNDOS = 60;
        /// <summary>La consulta de 12 y 24 meses: de noche, con tiempo.</summary>
        internal const int TIMEOUT_CIFRAS = 900;
        public const string TABLA_RASTRO_CAMBIO = "ClubMiembros";

        internal const string SQL_TABLAS = @"SELECT CASE WHEN OBJECT_ID('dbo.ClubMiembros', 'U') IS NOT NULL AND OBJECT_ID('dbo.ClubHistorial', 'U') IS NOT NULL
 AND OBJECT_ID('dbo.ClubPropuestas', 'U') IS NOT NULL AND OBJECT_ID('dbo.ClubFotos', 'U') IS NOT NULL AND OBJECT_ID('dbo.ClubFotosClientas', 'U') IS NOT NULL
 THEN 1 ELSE 0 END";

        internal const string SQL_PARAMETROS = @"SELECT RTRIM(Clave) AS Clave, RTRIM(ISNULL(Valor, '')) AS Valor FROM ParametrosUsuario WITH (NOLOCK)
WHERE Empresa = @empresa AND Usuario = '(defecto)' AND Clave LIKE 'Club.%'";

        // ---------------------------------------------------------------- LAS DEFINICIONES del club (un solo sitio, 14/12/26)
        // La foto nocturna (SQL_CIFRAS) y el desglose de una clienta (SQL_DESGLOSE) se construyen con estos trozos: lo que cuenta es lo mismo.

        /// <summary>Las líneas que pueden contar como compras: de PRODUCTO, facturadas, por Fecha Factura en [@desdeCompras, @hasta), empresa y espejo.</summary>
        internal const string FILTRO_LINEAS_COMPRAS = @"l.Empresa IN (@empresa, @espejo) AND l.Estado >= 4 AND l.TipoLinea = 1
  AND l.[Fecha Factura] >= @desdeCompras AND l.[Fecha Factura] < @hasta";

        /// <summary>Las que cuentan: sin el grupo de aparatos (las que no, se excluyen y el desglose las enseña aparte).</summary>
        internal const string NO_ES_APARATO = "(l.Grupo IS NULL OR l.Grupo <> @grupoAparatos)";

        /// <summary>Los impagados: TipoApunte 4 con importe y concepto que no es de gastos, por Fecha en [@desdeImpagados, @hasta), empresa y espejo.</summary>
        internal const string FILTRO_IMPAGADOS = @"e.Empresa IN (@empresa, @espejo) AND e.TipoApunte = '4' AND e.Importe > 0
  AND ISNULL(e.Concepto, '') NOT LIKE 'Gastos Impagado%' AND e.Fecha >= @desdeImpagados AND e.Fecha < @hasta";

        /// <summary>
        /// Compras = base imponible de las líneas de PRODUCTO facturadas (Estado ≥ 4, por Fecha Factura) en la empresa y en la espejo, sin el
        /// grupo de aparatos (<see cref="Constantes.Productos.GRUPO_APARATOS"/>); las de abonos y rectificativas van en negativo y restan.
        /// Impagado = el apunte de ExtractoCliente TipoApunte 4 cuyo concepto es el motivo (como el modelo de impagados de remesas #896); sin
        /// liquidar = con ImportePdte. Las fichas: las que tienen algo de eso más las titulares del club (sin nada, salen a cero).
        /// </summary>
        internal const string SQL_CIFRAS = @"
SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
CREATE TABLE #c (Cliente varchar(10) COLLATE DATABASE_DEFAULT NOT NULL PRIMARY KEY, Compras decimal(18, 2) NOT NULL);
INSERT INTO #c (Cliente, Compras)
SELECT RTRIM(l.[Nº Cliente]), CAST(SUM(l.[Base Imponible]) AS decimal(18, 2))
FROM LinPedidoVta l WITH (NOLOCK)
WHERE " + FILTRO_LINEAS_COMPRAS + @"
  AND " + NO_ES_APARATO + @"
GROUP BY RTRIM(l.[Nº Cliente]);

CREATE TABLE #i (Cliente varchar(10) COLLATE DATABASE_DEFAULT NOT NULL PRIMARY KEY, Impagados int NOT NULL, SinLiquidar int NOT NULL, MasAntiguo datetime NULL);
INSERT INTO #i (Cliente, Impagados, SinLiquidar, MasAntiguo)
SELECT RTRIM(e.[Número]), COUNT(*), SUM(CASE WHEN e.ImportePdte <> 0 THEN 1 ELSE 0 END), MIN(CASE WHEN e.ImportePdte <> 0 THEN e.Fecha END)
FROM ExtractoCliente e WITH (NOLOCK)
WHERE " + FILTRO_IMPAGADOS + @"
GROUP BY RTRIM(e.[Número]);

CREATE TABLE #t (Cliente varchar(10) COLLATE DATABASE_DEFAULT NOT NULL PRIMARY KEY);
INSERT INTO #t (Cliente) SELECT Cliente FROM #c UNION SELECT Cliente FROM #i;
IF OBJECT_ID('dbo.ClubMiembros', 'U') IS NOT NULL
    INSERT INTO #t (Cliente)
    SELECT DISTINCT RTRIM(m.Cliente) FROM dbo.ClubMiembros m WITH (NOLOCK)
    WHERE m.Empresa = @empresa AND NOT EXISTS (SELECT 1 FROM #t x WHERE x.Cliente = RTRIM(m.Cliente));

SELECT t.Cliente, ISNULL(c.Compras, 0) AS Compras, ISNULL(i.Impagados, 0) AS Impagados, ISNULL(i.SinLiquidar, 0) AS SinLiquidar, i.MasAntiguo,
       RTRIM(f.Nombre) AS Nombre, RTRIM(f.Vendedor) AS Vendedor, RTRIM(v.[Descripción]) AS NombreVendedor, v.Estado AS EstadoVendedor,
       f.Estado AS EstadoCliente
FROM #t t
LEFT JOIN #c c ON c.Cliente = t.Cliente
LEFT JOIN #i i ON i.Cliente = t.Cliente
OUTER APPLY (SELECT TOP 1 cl.Nombre, cl.Vendedor, cl.Estado FROM Clientes cl WITH (NOLOCK)
             WHERE cl.Empresa = @empresa AND cl.[Nº Cliente] = t.Cliente ORDER BY cl.ClientePrincipal DESC, cl.Contacto) f
LEFT JOIN Vendedores v WITH (NOLOCK) ON v.Empresa = @empresa AND v.[Número] = f.Vendedor;

DROP TABLE #c;
DROP TABLE #i;
DROP TABLE #t;";

        /// <summary>
        /// 14/12/26: el desglose de UNA clienta, en una ida con tres resultados: (1) el contacto principal de la ficha pedida (si no existe, no
        /// hay fila), (2) compras y aparatos por ficha y mes con las MISMAS condiciones que la foto, (3) los impagados que cuentan, del más
        /// reciente al más antiguo. Las fichas (@f0…@fN) las pone el código; por el índice de cliente.
        /// </summary>
        internal const string SQL_DESGLOSE = @"SET NOCOUNT ON;
SELECT TOP 1 RTRIM(cl.Nombre) AS Nombre, RTRIM(cl.Vendedor) AS Vendedor, RTRIM(v.[Descripción]) AS NombreVendedor, v.Estado AS EstadoVendedor,
       RTRIM(cl.[Población]) AS Poblacion
FROM Clientes cl WITH (NOLOCK)
LEFT JOIN Vendedores v WITH (NOLOCK) ON v.Empresa = cl.Empresa AND v.[Número] = cl.Vendedor
WHERE cl.Empresa = @empresa AND cl.[Nº Cliente] = @cliente
ORDER BY cl.ClientePrincipal DESC, cl.Contacto;

SELECT RTRIM(l.[Nº Cliente]) AS Cliente, YEAR(l.[Fecha Factura]) AS Anio, MONTH(l.[Fecha Factura]) AS Mes,
       CAST(SUM(CASE WHEN " + NO_ES_APARATO + @" THEN l.[Base Imponible] ELSE 0 END) AS decimal(18, 2)) AS Compras,
       CAST(SUM(CASE WHEN " + NO_ES_APARATO + @" THEN 0 ELSE l.[Base Imponible] END) AS decimal(18, 2)) AS Aparatos
FROM LinPedidoVta l WITH (NOLOCK)
WHERE l.[Nº Cliente] IN ({0}) AND " + FILTRO_LINEAS_COMPRAS + @"
GROUP BY RTRIM(l.[Nº Cliente]), YEAR(l.[Fecha Factura]), MONTH(l.[Fecha Factura]);

SELECT TOP (500) RTRIM(e.Empresa) AS Empresa, RTRIM(e.[Número]) AS Cliente, e.Fecha, e.Importe, e.ImportePdte, RTRIM(e.[Nº Documento]) AS Documento,
       RTRIM(e.Concepto) AS Concepto
FROM ExtractoCliente e WITH (NOLOCK)
WHERE e.[Número] IN ({0}) AND " + FILTRO_IMPAGADOS + @"
ORDER BY e.Fecha DESC;";

        /// <summary>
        /// 22/12/26 (materiales de difusión, decisión de Alberto): lo que ha comprado UNA clienta por FAMILIA, por ficha (la suma de las fichas
        /// la hace <see cref="ReglaFamiliasVisiblesClub.SumarPorFamilia"/>). Las MISMAS líneas que las compras del club
        /// (<see cref="FILTRO_LINEAS_COMPRAS"/>: producto, facturadas, empresa y espejo, por Fecha Factura en [@desdeCompras, @hasta); abonos y
        /// rectificativas restan solos) pero CON los aparatos (aquí se mira qué marcas compra, no el nivel). La familia es la de la línea
        /// (LinPedidoVta.Familia, FK a Familias por Empresa + Número; la espejo conserva el número al clonar la línea). Las fichas (@f0…@fN) las
        /// pone el código; por el índice de cliente. Sin probar contra la base real.
        /// </summary>
        internal const string SQL_COMPRAS_FAMILIA = @"SET NOCOUNT ON;
SELECT RTRIM(l.[Nº Cliente]) AS Cliente, RTRIM(l.Familia) AS Familia, CAST(SUM(l.[Base Imponible]) AS decimal(18, 2)) AS Compras
FROM LinPedidoVta l WITH (NOLOCK)
WHERE l.[Nº Cliente] IN ({0}) AND " + FILTRO_LINEAS_COMPRAS + @"
  AND l.Familia IS NOT NULL
GROUP BY RTRIM(l.[Nº Cliente]), RTRIM(l.Familia);";

        /// <summary>Como el impagado sin liquidar: una clienta con más fichas que esto es un dato roto.</summary>
        internal const int MAXIMO_FICHAS_DESGLOSE = 50;
        /// <summary>Trozo de la lectura de poblaciones y vendedores (parámetros por consulta, lejos del límite de 2.100).</summary>
        internal const int TROZO_DATOS = 500;

        /// <summary>14/12/26: la población del contacto principal de cada cliente (@c0…). Por el índice de cliente.</summary>
        internal const string SQL_POBLACIONES = @"SELECT x.Cliente, p.Poblacion FROM (VALUES {0}) x(Cliente)
OUTER APPLY (SELECT TOP 1 RTRIM(cl.[Población]) AS Poblacion FROM Clientes cl WITH (NOLOCK)
             WHERE cl.Empresa = @empresa AND cl.[Nº Cliente] = x.Cliente ORDER BY cl.ClientePrincipal DESC, cl.Contacto) p;";

        /// <summary>14/12/26: el nombre de cada vendedor (@v0…).</summary>
        internal const string SQL_NOMBRES_VENDEDOR = @"SELECT RTRIM([Número]) AS Vendedor, RTRIM([Descripción]) AS Nombre FROM Vendedores WITH (NOLOCK)
WHERE Empresa = @empresa AND [Número] IN ({0});";

        /// <summary>El impagado sin liquidar más antiguo de las fichas de UNA clienta (por el índice de cliente del extracto). Los parámetros @f0…@fN, los pone el código.</summary>
        internal const string SQL_IMPAGADO_SIN_LIQUIDAR = @"SELECT MIN(e.Fecha) FROM ExtractoCliente e WITH (NOLOCK)
WHERE e.Empresa IN (@empresa, @espejo) AND e.[Número] IN ({0}) AND e.TipoApunte = '4' AND e.Importe > 0 AND e.ImportePdte <> 0
  AND ISNULL(e.Concepto, '') NOT LIKE 'Gastos Impagado%' AND e.Fecha >= @desde";

        internal const string SQL_INSERTAR_FOTO = @"INSERT INTO dbo.ClubFotos (Empresa, Fecha, Desde, Hasta, Clientas, Usuario)
VALUES (@empresa, @fecha, @desde, @hasta, @clientas, @usuario); SELECT CAST(SCOPE_IDENTITY() AS int);";

        internal const string SQL_PURGAR_FOTOS = @"
DECLARE @quedan TABLE (Id int PRIMARY KEY);
INSERT INTO @quedan (Id) SELECT TOP (@cuantas) Id FROM dbo.ClubFotos WHERE Empresa = @empresa ORDER BY Id DESC;
DELETE fc FROM dbo.ClubFotosClientas fc INNER JOIN dbo.ClubFotos f ON f.Id = fc.FotoId
WHERE f.Empresa = @empresa AND f.Id NOT IN (SELECT Id FROM @quedan);
DELETE FROM dbo.ClubFotos WHERE Empresa = @empresa AND Id NOT IN (SELECT Id FROM @quedan);";

        internal const string SQL_ULTIMA_FOTO = @"
DECLARE @id int = (SELECT TOP 1 Id FROM dbo.ClubFotos WITH (NOLOCK) WHERE Empresa = @empresa ORDER BY Id DESC);
SELECT Id, RTRIM(Empresa) AS Empresa, Fecha, CAST(Desde AS datetime) AS Desde, CAST(Hasta AS datetime) AS Hasta, Clientas
FROM dbo.ClubFotos WITH (NOLOCK) WHERE Id = @id;
SELECT RTRIM(Cliente) AS Cliente, RTRIM(ISNULL(Fichas, '')) AS Fichas, RTRIM(Nombre) AS Nombre, RTRIM(Vendedor) AS Vendedor,
       RTRIM(NombreVendedor) AS NombreVendedor, EstadoVendedor, RTRIM(Aprobador) AS Aprobador, Compras12Meses, Impagados, ImpagadosSinLiquidar, ImpagadoMasAntiguo
FROM dbo.ClubFotosClientas WITH (NOLOCK) WHERE FotoId = @id;";

        internal const string SQL_MIEMBROS = @"SELECT RTRIM(Empresa) AS Empresa, RTRIM(Cliente) AS Cliente, RTRIM(Nivel) AS Nivel, Desde, RTRIM(AprobadoPor) AS AprobadoPor,
       Excepcion, MotivoExcepcion
FROM dbo.ClubMiembros WITH (NOLOCK) WHERE Empresa = @empresa";

        private const string COLUMNAS_PROPUESTA = @"Id, RTRIM(Empresa) AS Empresa, RTRIM(Cliente) AS Cliente, Nombre, RTRIM(Tipo) AS Tipo, RTRIM(Causa) AS Causa,
       RTRIM(NivelActual) AS NivelActual, RTRIM(NivelPropuesto) AS NivelPropuesto, RTRIM(Revision) AS Revision, RTRIM(Periodo) AS Periodo, FotoId,
       Compras12Meses, Minimo, Impagados, ImpagadosSinLiquidar, RTRIM(Vendedor) AS Vendedor, RTRIM(Aprobador) AS Aprobador, RTRIM(Estado) AS Estado,
       Creada, RTRIM(ResueltaPor) AS ResueltaPor, ResueltaEl, Motivo";

        internal const string SQL_PROPUESTAS = "SELECT " + COLUMNAS_PROPUESTA + @" FROM dbo.ClubPropuestas WITH (NOLOCK)
WHERE Empresa = @empresa AND (@estado IS NULL OR Estado = @estado) AND (@desde IS NULL OR Creada >= @desde) ORDER BY Id";

        internal const string SQL_PROPUESTA = "SELECT " + COLUMNAS_PROPUESTA + " FROM dbo.ClubPropuestas WITH (NOLOCK) WHERE Id = @id";

        internal const string SQL_CADUCAR = @"UPDATE dbo.ClubPropuestas SET Estado = 'Caducada', ResueltaPor = @usuario, ResueltaEl = GETDATE(),
       Motivo = @motivo WHERE Id = @id AND Estado = 'Pendiente'";

        internal const string SQL_INSERTAR_PROPUESTA = @"INSERT INTO dbo.ClubPropuestas (Empresa, Cliente, Nombre, Tipo, Causa, NivelActual, NivelPropuesto,
       Revision, Periodo, FotoId, Compras12Meses, Minimo, Impagados, ImpagadosSinLiquidar, Vendedor, Aprobador, Estado, Creada)
VALUES (@empresa, @cliente, @nombre, @tipo, @causa, @nivelActual, @nivelPropuesto, @revision, @periodo, @fotoId, @compras, @minimo, @impagados,
       @sinLiquidar, @vendedor, @aprobador, 'Pendiente', GETDATE())";

        internal const string SQL_RASTRO = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@tabla, @anterior, @nuevo, @usuario)";
        internal const string SQL_RASTROS_DESDE = "SELECT CAST(m.Anterior AS nvarchar(200)) FROM dbo.Modificaciones m WITH (NOLOCK) WHERE m.Tabla = @tabla AND m.Fecha >= @desde";
        internal const string SQL_HAY_RASTRO = "SELECT COUNT(*) FROM dbo.Modificaciones m WITH (NOLOCK) WHERE m.Tabla = @tabla AND CAST(m.Anterior AS nvarchar(200)) = @clave";

        internal const string SQL_APPLOCK = @"DECLARE @r int; EXEC @r = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000; SELECT @r;";

        internal const string SQL_ESTADO_PROPUESTA = "SELECT RTRIM(Estado) FROM dbo.ClubPropuestas WITH (UPDLOCK, HOLDLOCK) WHERE Id = @id";
        internal const string SQL_MIEMBRO = "SELECT RTRIM(Nivel) FROM dbo.ClubMiembros WITH (UPDLOCK, HOLDLOCK) WHERE Empresa = @empresa AND Cliente = @cliente";
        internal const string SQL_CUENTAS_NIVEL = @"SELECT COUNT(*), ISNULL(SUM(CASE WHEN Excepcion = 1 THEN 1 ELSE 0 END), 0) FROM dbo.ClubMiembros
WHERE Empresa = @empresa AND Nivel = @nivel AND Cliente <> @cliente";

        internal const string SQL_GUARDAR_MIEMBRO = @"
IF EXISTS (SELECT 1 FROM dbo.ClubMiembros WHERE Empresa = @empresa AND Cliente = @cliente)
    UPDATE dbo.ClubMiembros SET Nivel = @nivel, Desde = CASE WHEN Nivel = @nivel THEN Desde ELSE GETDATE() END, AprobadoPor = @usuario,
           Excepcion = @excepcion, MotivoExcepcion = @motivoExcepcion, PropuestaId = @propuestaId, Modificado = GETDATE()
    WHERE Empresa = @empresa AND Cliente = @cliente;
ELSE
    INSERT INTO dbo.ClubMiembros (Empresa, Cliente, Nivel, Desde, AprobadoPor, Excepcion, MotivoExcepcion, PropuestaId, Modificado)
    VALUES (@empresa, @cliente, @nivel, GETDATE(), @usuario, @excepcion, @motivoExcepcion, @propuestaId, GETDATE());";

        internal const string SQL_BORRAR_MIEMBRO = "DELETE FROM dbo.ClubMiembros WHERE Empresa = @empresa AND Cliente = @cliente";

        internal const string SQL_HISTORIAL = @"INSERT INTO dbo.ClubHistorial (Empresa, Cliente, NivelAnterior, NivelNuevo, Tipo, Fecha, Usuario, Motivo, PropuestaId, Excepcion, Compras12Meses)
VALUES (@empresa, @cliente, @nivelAnterior, @nivelNuevo, @tipo, GETDATE(), @usuario, @motivo, @propuestaId, @excepcion, @compras)";

        internal const string SQL_RESOLVER_PROPUESTA = @"UPDATE dbo.ClubPropuestas SET Estado = @estado, ResueltaPor = @usuario, ResueltaEl = GETDATE(), Motivo = @motivo
WHERE Id = @id AND Estado = 'Pendiente'";

        private readonly string cadenaConexion;

        public RepositorioClubSql(string cadenaConexion)
        {
            if (string.IsNullOrWhiteSpace(cadenaConexion))
            {
                throw new ArgumentNullException(nameof(cadenaConexion));
            }
            this.cadenaConexion = RepositorioSombraModoServicioSql.SinAlistar(cadenaConexion);
        }

        public static RepositorioClubSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new RepositorioClubSql(new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = NOMBRE_APLICACION }.ConnectionString);
        }

        private SqlConnection Abrir()
        {
            var conexion = new SqlConnection(cadenaConexion);
            conexion.Open();
            return conexion;
        }

        private static SqlCommand Comando(SqlConnection conexion, string sql, SqlTransaction transaccion = null, int timeout = TIMEOUT_SEGUNDOS) =>
            new SqlCommand(sql, conexion, transaccion) { CommandTimeout = timeout };

        public bool ExistenTablas()
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_TABLAS))
            {
                return Convert.ToInt32(comando.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
            }
        }

        public Dictionary<string, string> LeerParametros(string empresa)
        {
            var valores = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_PARAMETROS))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        valores[Cadena(r, "Clave")] = Cadena(r, "Valor");
                    }
                }
            }
            return valores;
        }

        public List<CifraFichaClub> LeerCifras(string empresa, DateTime desdeCompras, DateTime desdeImpagados, DateTime hasta)
        {
            var lista = new List<CifraFichaClub>();
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_CIFRAS, timeout: TIMEOUT_CIFRAS))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@espejo", SqlDbType.Char, 3).Value = Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO;
                comando.Parameters.Add("@desdeCompras", SqlDbType.DateTime).Value = desdeCompras;
                comando.Parameters.Add("@desdeImpagados", SqlDbType.DateTime).Value = desdeImpagados;
                comando.Parameters.Add("@hasta", SqlDbType.DateTime).Value = hasta;
                comando.Parameters.Add("@grupoAparatos", SqlDbType.Char, 3).Value = Constantes.Productos.GRUPO_APARATOS;
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        lista.Add(new CifraFichaClub
                        {
                            Cliente = Cadena(r, "Cliente"),
                            Compras = Convert.ToDecimal(r["Compras"], CultureInfo.InvariantCulture),
                            Impagados = Convert.ToInt32(r["Impagados"], CultureInfo.InvariantCulture),
                            ImpagadosSinLiquidar = Convert.ToInt32(r["SinLiquidar"], CultureInfo.InvariantCulture),
                            ImpagadoMasAntiguo = Fecha(r, "MasAntiguo"),
                            Nombre = Cadena(r, "Nombre"),
                            Vendedor = Cadena(r, "Vendedor"),
                            NombreVendedor = Cadena(r, "NombreVendedor"),
                            EstadoVendedor = Corto(r, "EstadoVendedor"),
                            EstadoCliente = Corto(r, "EstadoCliente")
                        });
                    }
                }
            }
            return lista;
        }

        public int GuardarFoto(FotoClub foto, string usuario, int fotosQueSeGuardan)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                int id;
                using (SqlCommand comando = Comando(conexion, SQL_INSERTAR_FOTO, transaccion))
                {
                    comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = foto.Empresa;
                    comando.Parameters.Add("@fecha", SqlDbType.DateTime).Value = foto.Fecha;
                    comando.Parameters.Add("@desde", SqlDbType.Date).Value = foto.Desde.Date;
                    comando.Parameters.Add("@hasta", SqlDbType.Date).Value = foto.Hasta.Date;
                    comando.Parameters.Add("@clientas", SqlDbType.Int).Value = foto.Filas.Count;
                    comando.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = Texto(UsuarioAuditoriaHelper.ParaAuditoria(usuario), 50);
                    id = Convert.ToInt32(comando.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
                var tabla = new DataTable();
                tabla.Columns.Add("FotoId", typeof(int));
                tabla.Columns.Add("Cliente", typeof(string));
                tabla.Columns.Add("Fichas", typeof(string));
                tabla.Columns.Add("Nombre", typeof(string));
                tabla.Columns.Add("Vendedor", typeof(string));
                tabla.Columns.Add("NombreVendedor", typeof(string));
                tabla.Columns.Add("EstadoVendedor", typeof(short));
                tabla.Columns.Add("Aprobador", typeof(string));
                tabla.Columns.Add("Compras12Meses", typeof(decimal));
                tabla.Columns.Add("Impagados", typeof(int));
                tabla.Columns.Add("ImpagadosSinLiquidar", typeof(int));
                tabla.Columns.Add("ImpagadoMasAntiguo", typeof(DateTime));
                foreach (FotoClientaClub f in foto.Filas)
                {
                    tabla.Rows.Add(id, Texto(f.Cliente, 10), Texto(string.Join(",", f.Fichas ?? new List<string>()), 500), Texto(f.Nombre, 100),
                        Texto(f.Vendedor, 10), Texto(f.NombreVendedor, 50), (object)f.EstadoVendedor ?? DBNull.Value, Texto(f.Aprobador, 10),
                        f.Compras12Meses, f.Impagados, f.ImpagadosSinLiquidar, (object)f.ImpagadoMasAntiguo ?? DBNull.Value);
                }
                using (var copia = new SqlBulkCopy(conexion, SqlBulkCopyOptions.Default, transaccion)
                {
                    DestinationTableName = "dbo.ClubFotosClientas",
                    BulkCopyTimeout = TIMEOUT_CIFRAS
                })
                {
                    foreach (DataColumn columna in tabla.Columns)
                    {
                        _ = copia.ColumnMappings.Add(columna.ColumnName, columna.ColumnName);
                    }
                    copia.WriteToServer(tabla);
                }
                using (SqlCommand comando = Comando(conexion, SQL_PURGAR_FOTOS, transaccion))
                {
                    comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = foto.Empresa;
                    comando.Parameters.Add("@cuantas", SqlDbType.Int).Value = Math.Max(1, fotosQueSeGuardan);
                    _ = comando.ExecuteNonQuery();
                }
                transaccion.Commit();
                return id;
            }
        }

        public FotoClub LeerUltimaFoto(string empresa)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_ULTIMA_FOTO))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    if (!r.Read())
                    {
                        return null;
                    }
                    var foto = new FotoClub
                    {
                        Id = Convert.ToInt32(r["Id"], CultureInfo.InvariantCulture),
                        Empresa = Cadena(r, "Empresa"),
                        Fecha = Convert.ToDateTime(r["Fecha"], CultureInfo.InvariantCulture),
                        Desde = Convert.ToDateTime(r["Desde"], CultureInfo.InvariantCulture),
                        Hasta = Convert.ToDateTime(r["Hasta"], CultureInfo.InvariantCulture),
                        Clientas = Convert.ToInt32(r["Clientas"], CultureInfo.InvariantCulture)
                    };
                    if (r.NextResult())
                    {
                        while (r.Read())
                        {
                            foto.Filas.Add(new FotoClientaClub
                            {
                                Cliente = Cadena(r, "Cliente"),
                                Fichas = (Cadena(r, "Fichas") ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                                    .Select(x => x.Trim()).ToList(),
                                Nombre = Cadena(r, "Nombre"),
                                Vendedor = Cadena(r, "Vendedor"),
                                NombreVendedor = Cadena(r, "NombreVendedor"),
                                EstadoVendedor = Corto(r, "EstadoVendedor"),
                                Aprobador = Cadena(r, "Aprobador"),
                                Compras12Meses = Convert.ToDecimal(r["Compras12Meses"], CultureInfo.InvariantCulture),
                                Impagados = Convert.ToInt32(r["Impagados"], CultureInfo.InvariantCulture),
                                ImpagadosSinLiquidar = Convert.ToInt32(r["ImpagadosSinLiquidar"], CultureInfo.InvariantCulture),
                                ImpagadoMasAntiguo = Fecha(r, "ImpagadoMasAntiguo")
                            });
                        }
                    }
                    return foto;
                }
            }
        }

        public List<MiembroClub> LeerMiembros(string empresa)
        {
            var lista = new List<MiembroClub>();
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_MIEMBROS))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        lista.Add(new MiembroClub
                        {
                            Empresa = Cadena(r, "Empresa"),
                            Cliente = Cadena(r, "Cliente"),
                            Nivel = ReglaNivelClub.Leer(Cadena(r, "Nivel")),
                            Desde = Convert.ToDateTime(r["Desde"], CultureInfo.InvariantCulture),
                            AprobadoPor = Cadena(r, "AprobadoPor"),
                            Excepcion = Convert.ToBoolean(r["Excepcion"], CultureInfo.InvariantCulture),
                            MotivoExcepcion = Cadena(r, "MotivoExcepcion")
                        });
                    }
                }
            }
            return lista;
        }

        public List<PropuestaClub> LeerPropuestas(string empresa, string estado, DateTime? desde)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_PROPUESTAS))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@estado", SqlDbType.VarChar, 10).Value = (object)estado ?? DBNull.Value;
                comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = (object)desde ?? DBNull.Value;
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    return LeerPropuestas(r);
                }
            }
        }

        public PropuestaClub LeerPropuesta(int id)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_PROPUESTA))
            {
                comando.Parameters.Add("@id", SqlDbType.Int).Value = id;
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    return LeerPropuestas(r).FirstOrDefault();
                }
            }
        }

        internal static List<PropuestaClub> LeerPropuestas(IDataReader r)
        {
            var lista = new List<PropuestaClub>();
            while (r.Read())
            {
                lista.Add(new PropuestaClub
                {
                    Id = Convert.ToInt32(r["Id"], CultureInfo.InvariantCulture),
                    Empresa = Cadena(r, "Empresa"),
                    Cliente = Cadena(r, "Cliente"),
                    Nombre = Cadena(r, "Nombre"),
                    Tipo = Cadena(r, "Tipo"),
                    Causa = Cadena(r, "Causa"),
                    NivelActual = ReglaNivelClub.Leer(Cadena(r, "NivelActual")),
                    NivelPropuesto = ReglaNivelClub.Leer(Cadena(r, "NivelPropuesto")),
                    Revision = Cadena(r, "Revision"),
                    Periodo = Cadena(r, "Periodo"),
                    FotoId = r["FotoId"] == DBNull.Value ? (int?)null : Convert.ToInt32(r["FotoId"], CultureInfo.InvariantCulture),
                    Compras12Meses = Convert.ToDecimal(r["Compras12Meses"], CultureInfo.InvariantCulture),
                    Minimo = Convert.ToDecimal(r["Minimo"], CultureInfo.InvariantCulture),
                    Impagados = Convert.ToInt32(r["Impagados"], CultureInfo.InvariantCulture),
                    ImpagadosSinLiquidar = Convert.ToInt32(r["ImpagadosSinLiquidar"], CultureInfo.InvariantCulture),
                    Vendedor = Cadena(r, "Vendedor"),
                    Aprobador = Cadena(r, "Aprobador"),
                    Estado = Cadena(r, "Estado"),
                    Creada = Convert.ToDateTime(r["Creada"], CultureInfo.InvariantCulture),
                    ResueltaPor = Cadena(r, "ResueltaPor"),
                    ResueltaEl = Fecha(r, "ResueltaEl"),
                    Motivo = Cadena(r, "Motivo")
                });
            }
            return lista;
        }

        public void GuardarRevision(string empresa, ReglaPropuestasClub.PlanRevision plan, int? fotoId, string claveRastro, string usuario)
        {
            string auditoria = Texto(UsuarioAuditoriaHelper.ParaAuditoria(usuario), 50);
            using (SqlConnection conexion = Abrir())
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                foreach (PropuestaClub caduca in plan.Caducan)
                {
                    using (SqlCommand comando = Comando(conexion, SQL_CADUCAR, transaccion))
                    {
                        comando.Parameters.Add("@id", SqlDbType.Int).Value = caduca.Id;
                        comando.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = auditoria;
                        comando.Parameters.Add("@motivo", SqlDbType.NVarChar, 500).Value = "Ya no se propone en la revisión " + claveRastro + ".";
                        _ = comando.ExecuteNonQuery();
                    }
                }
                foreach (PropuestaClub nueva in plan.Nuevas)
                {
                    using (SqlCommand comando = Comando(conexion, SQL_INSERTAR_PROPUESTA, transaccion))
                    {
                        comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                        comando.Parameters.Add("@cliente", SqlDbType.VarChar, 10).Value = Texto(nueva.Cliente, 10);
                        comando.Parameters.Add("@nombre", SqlDbType.NVarChar, 100).Value = (object)Texto(nueva.Nombre, 100) ?? DBNull.Value;
                        comando.Parameters.Add("@tipo", SqlDbType.VarChar, 10).Value = nueva.Tipo;
                        comando.Parameters.Add("@causa", SqlDbType.VarChar, 15).Value = nueva.Causa;
                        comando.Parameters.Add("@nivelActual", SqlDbType.VarChar, 10).Value = (object)ReglaNivelClub.Texto(nueva.NivelActual) ?? DBNull.Value;
                        comando.Parameters.Add("@nivelPropuesto", SqlDbType.VarChar, 10).Value = (object)ReglaNivelClub.Texto(nueva.NivelPropuesto) ?? DBNull.Value;
                        comando.Parameters.Add("@revision", SqlDbType.VarChar, 15).Value = nueva.Revision;
                        comando.Parameters.Add("@periodo", SqlDbType.Char, 7).Value = nueva.Periodo;
                        comando.Parameters.Add("@fotoId", SqlDbType.Int).Value = (object)fotoId ?? DBNull.Value;
                        comando.Parameters.Add("@compras", SqlDbType.Decimal).Value = nueva.Compras12Meses;
                        comando.Parameters["@compras"].Precision = 18;
                        comando.Parameters["@compras"].Scale = 2;
                        comando.Parameters.Add("@minimo", SqlDbType.Decimal).Value = nueva.Minimo;
                        comando.Parameters["@minimo"].Precision = 18;
                        comando.Parameters["@minimo"].Scale = 2;
                        comando.Parameters.Add("@impagados", SqlDbType.Int).Value = nueva.Impagados;
                        comando.Parameters.Add("@sinLiquidar", SqlDbType.Int).Value = nueva.ImpagadosSinLiquidar;
                        comando.Parameters.Add("@vendedor", SqlDbType.VarChar, 10).Value = (object)Texto(nueva.Vendedor, 10) ?? DBNull.Value;
                        comando.Parameters.Add("@aprobador", SqlDbType.VarChar, 10).Value = nueva.Aprobador ?? AprobadoresClub.CALLE;
                        _ = comando.ExecuteNonQuery();
                    }
                }
                Rastro(conexion, transaccion, "ClubRevision", claveRastro,
                    $"{plan.Nuevas.Count} nuevas, {plan.Caducan.Count} caducadas, {plan.Siguen.Count} siguen", auditoria);
                transaccion.Commit();
            }
        }

        public bool HayRastro(string tabla, string clave)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_HAY_RASTRO))
            {
                comando.Parameters.Add("@tabla", SqlDbType.NVarChar, 50).Value = tabla;
                comando.Parameters.Add("@clave", SqlDbType.NVarChar, 200).Value = clave;
                return Convert.ToInt32(comando.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
            }
        }

        public List<string> LeerRastros(string tabla, DateTime desde)
        {
            var lista = new List<string>();
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_RASTROS_DESDE))
            {
                comando.Parameters.Add("@tabla", SqlDbType.NVarChar, 50).Value = tabla;
                comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        if (r[0] != DBNull.Value)
                        {
                            lista.Add(Convert.ToString(r[0], CultureInfo.InvariantCulture).Trim());
                        }
                    }
                }
            }
            return lista;
        }

        public void Apuntar(string tabla, string clave, string detalle, string usuario)
        {
            using (SqlConnection conexion = Abrir())
            {
                Rastro(conexion, null, tabla, clave, detalle, Texto(UsuarioAuditoriaHelper.ParaAuditoria(usuario), 50));
            }
        }

        public DateTime? LeerImpagadoSinLiquidar(string empresa, IEnumerable<string> fichas, DateTime desde)
        {
            List<string> lista = (fichas ?? Enumerable.Empty<string>()).Select(f => f?.Trim()).Where(f => !string.IsNullOrEmpty(f))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToList();
            if (!lista.Any())
            {
                return null;
            }
            string nombres = string.Join(", ", lista.Select((f, i) => "@f" + i.ToString(CultureInfo.InvariantCulture)));
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, string.Format(CultureInfo.InvariantCulture, SQL_IMPAGADO_SIN_LIQUIDAR, nombres)))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@espejo", SqlDbType.Char, 3).Value = Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO;
                comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
                for (int i = 0; i < lista.Count; i++)
                {
                    comando.Parameters.Add("@f" + i.ToString(CultureInfo.InvariantCulture), SqlDbType.Char, 10).Value = lista[i];
                }
                object valor = comando.ExecuteScalar();
                return valor == null || valor == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(valor, CultureInfo.InvariantCulture);
            }
        }

        public DatosClientasClub LeerDatosClientas(string empresa, IReadOnlyCollection<string> clientes, IReadOnlyCollection<string> vendedores)
        {
            var datos = new DatosClientasClub();
            List<string> listaClientes = Limpia(clientes);
            List<string> listaVendedores = Limpia(vendedores);
            if (!listaClientes.Any() && !listaVendedores.Any())
            {
                return datos;
            }
            using (SqlConnection conexion = Abrir())
            {
                for (int inicio = 0; inicio < Math.Max(listaClientes.Count, listaVendedores.Count); inicio += TROZO_DATOS)
                {
                    List<string> trozoClientes = listaClientes.Skip(inicio).Take(TROZO_DATOS).ToList();
                    List<string> trozoVendedores = listaVendedores.Skip(inicio).Take(TROZO_DATOS).ToList();
                    using (SqlCommand comando = Comando(conexion, SqlDatosClientas(trozoClientes.Count, trozoVendedores.Count)))
                    {
                        comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                        for (int i = 0; i < trozoClientes.Count; i++)
                        {
                            comando.Parameters.Add("@c" + i.ToString(CultureInfo.InvariantCulture), SqlDbType.Char, 10).Value = trozoClientes[i];
                        }
                        for (int i = 0; i < trozoVendedores.Count; i++)
                        {
                            comando.Parameters.Add("@v" + i.ToString(CultureInfo.InvariantCulture), SqlDbType.VarChar, 10).Value = trozoVendedores[i];
                        }
                        using (SqlDataReader r = comando.ExecuteReader())
                        {
                            if (trozoClientes.Any())
                            {
                                while (r.Read())
                                {
                                    string cliente = Cadena(r, "Cliente");
                                    if (!string.IsNullOrEmpty(cliente))
                                    {
                                        datos.Poblaciones[cliente] = Cadena(r, "Poblacion");
                                    }
                                }
                                _ = r.NextResult();
                            }
                            if (trozoVendedores.Any())
                            {
                                while (r.Read())
                                {
                                    string vendedor = Cadena(r, "Vendedor");
                                    if (!string.IsNullOrEmpty(vendedor))
                                    {
                                        datos.NombresVendedor[vendedor] = Cadena(r, "Nombre");
                                    }
                                }
                            }
                        }
                    }
                }
            }
            return datos;
        }

        /// <summary>El SQL de un trozo: las poblaciones de <paramref name="clientes"/> y los nombres de <paramref name="vendedores"/> (lo que haya).</summary>
        internal static string SqlDatosClientas(int clientes, int vendedores) =>
            (clientes > 0 ? string.Format(CultureInfo.InvariantCulture, SQL_POBLACIONES,
                string.Join(", ", Enumerable.Range(0, clientes).Select(i => "(@c" + i.ToString(CultureInfo.InvariantCulture) + ")"))) : string.Empty)
            + (clientes > 0 && vendedores > 0 ? Environment.NewLine : string.Empty)
            + (vendedores > 0 ? string.Format(CultureInfo.InvariantCulture, SQL_NOMBRES_VENDEDOR,
                string.Join(", ", Enumerable.Range(0, vendedores).Select(i => "@v" + i.ToString(CultureInfo.InvariantCulture)))) : string.Empty);

        private static List<string> Limpia(IEnumerable<string> valores) =>
            (valores ?? Enumerable.Empty<string>()).Select(v => v?.Trim()).Where(v => !string.IsNullOrEmpty(v))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>El SQL del desglose con <paramref name="fichas"/> parámetros @f0…</summary>
        internal static string SqlDesglose(int fichas) => string.Format(CultureInfo.InvariantCulture, SQL_DESGLOSE,
            string.Join(", ", Enumerable.Range(0, Math.Max(1, fichas)).Select(i => "@f" + i.ToString(CultureInfo.InvariantCulture))));

        public DesgloseComprasClub LeerDesgloseCompras(string empresa, string cliente, IReadOnlyCollection<string> fichas, DateTime desdeCompras,
            DateTime desdeImpagados, DateTime hasta)
        {
            List<string> lista = Limpia(new[] { cliente }.Concat(fichas ?? new List<string>())).Take(MAXIMO_FICHAS_DESGLOSE).ToList();
            var desglose = new DesgloseComprasClub();
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SqlDesglose(lista.Count)))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@espejo", SqlDbType.Char, 3).Value = Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO;
                comando.Parameters.Add("@cliente", SqlDbType.Char, 10).Value = cliente?.Trim() ?? string.Empty;
                comando.Parameters.Add("@desdeCompras", SqlDbType.DateTime).Value = desdeCompras;
                comando.Parameters.Add("@desdeImpagados", SqlDbType.DateTime).Value = desdeImpagados;
                comando.Parameters.Add("@hasta", SqlDbType.DateTime).Value = hasta;
                comando.Parameters.Add("@grupoAparatos", SqlDbType.Char, 3).Value = Constantes.Productos.GRUPO_APARATOS;
                for (int i = 0; i < Math.Max(1, lista.Count); i++)
                {
                    comando.Parameters.Add("@f" + i.ToString(CultureInfo.InvariantCulture), SqlDbType.Char, 10).Value = i < lista.Count ? lista[i] : string.Empty;
                }
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    if (r.Read())
                    {
                        desglose.Existe = true;
                        desglose.Nombre = Cadena(r, "Nombre");
                        desglose.Vendedor = Cadena(r, "Vendedor");
                        desglose.NombreVendedor = Cadena(r, "NombreVendedor");
                        desglose.EstadoVendedor = Corto(r, "EstadoVendedor");
                        desglose.Poblacion = Cadena(r, "Poblacion");
                    }
                    if (r.NextResult())
                    {
                        while (r.Read())
                        {
                            desglose.Compras.Add(new CompraMesFichaClub
                            {
                                Cliente = Cadena(r, "Cliente"),
                                Anio = Convert.ToInt32(r["Anio"], CultureInfo.InvariantCulture),
                                Mes = Convert.ToInt32(r["Mes"], CultureInfo.InvariantCulture),
                                Compras = Convert.ToDecimal(r["Compras"], CultureInfo.InvariantCulture),
                                Aparatos = Convert.ToDecimal(r["Aparatos"], CultureInfo.InvariantCulture)
                            });
                        }
                    }
                    if (r.NextResult())
                    {
                        while (r.Read())
                        {
                            decimal pendiente = r["ImportePdte"] == DBNull.Value ? 0m : Convert.ToDecimal(r["ImportePdte"], CultureInfo.InvariantCulture);
                            desglose.Impagados.Add(new ImpagadoClubDTO
                            {
                                Empresa = Cadena(r, "Empresa"),
                                Cliente = Cadena(r, "Cliente"),
                                Fecha = Convert.ToDateTime(r["Fecha"], CultureInfo.InvariantCulture),
                                Importe = Convert.ToDecimal(r["Importe"], CultureInfo.InvariantCulture),
                                Pendiente = pendiente,
                                SinLiquidar = pendiente != 0m,
                                Documento = Cadena(r, "Documento"),
                                Concepto = Cadena(r, "Concepto")
                            });
                        }
                    }
                }
            }
            return desglose;
        }

        /// <summary>El SQL de las compras por familia con <paramref name="fichas"/> parámetros @f0…</summary>
        internal static string SqlComprasFamilia(int fichas) => string.Format(CultureInfo.InvariantCulture, SQL_COMPRAS_FAMILIA,
            string.Join(", ", Enumerable.Range(0, Math.Max(1, fichas)).Select(i => "@f" + i.ToString(CultureInfo.InvariantCulture))));

        public List<CompraFamiliaClub> LeerComprasPorFamilia(string empresa, IReadOnlyCollection<string> fichas, DateTime desde, DateTime hasta)
        {
            List<string> lista = Limpia(fichas).Take(MAXIMO_FICHAS_DESGLOSE).ToList();
            var compras = new List<CompraFamiliaClub>();
            if (lista.Count == 0)
            {
                return compras;
            }
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SqlComprasFamilia(lista.Count)))
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@espejo", SqlDbType.Char, 3).Value = Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO;
                comando.Parameters.Add("@desdeCompras", SqlDbType.DateTime).Value = desde;
                comando.Parameters.Add("@hasta", SqlDbType.DateTime).Value = hasta;
                for (int i = 0; i < lista.Count; i++)
                {
                    comando.Parameters.Add("@f" + i.ToString(CultureInfo.InvariantCulture), SqlDbType.Char, 10).Value = lista[i];
                }
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        compras.Add(new CompraFamiliaClub
                        {
                            Cliente = Cadena(r, "Cliente"),
                            Familia = Cadena(r, "Familia"),
                            Compras = Convert.ToDecimal(r["Compras"], CultureInfo.InvariantCulture)
                        });
                    }
                }
            }
            return compras;
        }

        public ResultadoCambioClub AplicarCambio(CambioClub c)
        {
            string usuario = Texto(UsuarioAuditoriaHelper.ParaAuditoria(c.Usuario), 50);
            using (SqlConnection conexion = Abrir())
            using (SqlTransaction transaccion = conexion.BeginTransaction())
            {
                using (SqlCommand bloqueo = Comando(conexion, SQL_APPLOCK, transaccion))
                {
                    bloqueo.Parameters.Add("@recurso", SqlDbType.NVarChar, 255).Value = "ClubMiembros:" + c.Empresa?.Trim();
                    if (Convert.ToInt32(bloqueo.ExecuteScalar(), CultureInfo.InvariantCulture) < 0)
                    {
                        transaccion.Rollback();
                        return new ResultadoCambioClub { Codigo = ResultadoCambioClub.REGISTRO_CAMBIADO, Mensaje = "Otra persona está cambiando el club ahora mismo: inténtelo de nuevo." };
                    }
                }
                if (c.PropuestaId.HasValue)
                {
                    using (SqlCommand comando = Comando(conexion, SQL_ESTADO_PROPUESTA, transaccion))
                    {
                        comando.Parameters.Add("@id", SqlDbType.Int).Value = c.PropuestaId.Value;
                        string estado = Convert.ToString(comando.ExecuteScalar(), CultureInfo.InvariantCulture)?.Trim();
                        estado = string.IsNullOrEmpty(estado) ? null : estado;
                        if (estado != EstadosPropuestaClub.PENDIENTE)
                        {
                            transaccion.Rollback();
                            return new ResultadoCambioClub { Codigo = ResultadoCambioClub.YA_RESUELTA, Mensaje = $"La propuesta ya no está pendiente ({estado ?? "no existe"})." };
                        }
                    }
                }
                NivelClub actual;
                using (SqlCommand comando = Comando(conexion, SQL_MIEMBRO, transaccion))
                {
                    comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = c.Empresa;
                    comando.Parameters.Add("@cliente", SqlDbType.VarChar, 10).Value = c.Cliente;
                    actual = ReglaNivelClub.Leer(Convert.ToString(comando.ExecuteScalar(), CultureInfo.InvariantCulture));
                }
                if (actual != c.NivelAnterior)
                {
                    transaccion.Rollback();
                    return new ResultadoCambioClub
                    {
                        Codigo = ResultadoCambioClub.REGISTRO_CAMBIADO,
                        Mensaje = $"La clienta {c.Cliente} ya no está como se propuso: ahora es {(actual == NivelClub.Ninguno ? "no miembro" : actual.ToString())}."
                    };
                }
                if (c.CambiaMiembro && c.Excepcion && c.NivelNuevo != NivelClub.Ninguno)
                {
                    int miembros, excepciones;
                    using (SqlCommand comando = Comando(conexion, SQL_CUENTAS_NIVEL, transaccion))
                    {
                        comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = c.Empresa;
                        comando.Parameters.Add("@nivel", SqlDbType.VarChar, 10).Value = c.NivelNuevo.ToString();
                        comando.Parameters.Add("@cliente", SqlDbType.VarChar, 10).Value = c.Cliente;
                        using (SqlDataReader r = comando.ExecuteReader())
                        {
                            _ = r.Read();
                            miembros = Convert.ToInt32(r[0], CultureInfo.InvariantCulture) + 1;
                            excepciones = Convert.ToInt32(r[1], CultureInfo.InvariantCulture) + 1;
                        }
                    }
                    if (!ReglaExcepcionesClub.Cabe(miembros, excepciones, c.TopeExcepciones))
                    {
                        transaccion.Rollback();
                        return new ResultadoCambioClub
                        {
                            Codigo = ResultadoCambioClub.TOPE_EXCEPCIONES,
                            Mensaje = ReglaExcepcionesClub.MensajeTope(c.NivelNuevo, miembros, excepciones, c.TopeExcepciones)
                        };
                    }
                }
                if (c.CambiaMiembro)
                {
                    using (SqlCommand comando = Comando(conexion, c.NivelNuevo == NivelClub.Ninguno ? SQL_BORRAR_MIEMBRO : SQL_GUARDAR_MIEMBRO, transaccion))
                    {
                        comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = c.Empresa;
                        comando.Parameters.Add("@cliente", SqlDbType.VarChar, 10).Value = c.Cliente;
                        if (c.NivelNuevo != NivelClub.Ninguno)
                        {
                            comando.Parameters.Add("@nivel", SqlDbType.VarChar, 10).Value = c.NivelNuevo.ToString();
                            comando.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = usuario;
                            comando.Parameters.Add("@excepcion", SqlDbType.Bit).Value = c.Excepcion;
                            comando.Parameters.Add("@motivoExcepcion", SqlDbType.NVarChar, 500).Value = c.Excepcion ? (object)Texto(c.MotivoExcepcion, 500) : DBNull.Value;
                            comando.Parameters.Add("@propuestaId", SqlDbType.Int).Value = (object)c.PropuestaId ?? DBNull.Value;
                        }
                        _ = comando.ExecuteNonQuery();
                    }
                    using (SqlCommand comando = Comando(conexion, SQL_HISTORIAL, transaccion))
                    {
                        comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = c.Empresa;
                        comando.Parameters.Add("@cliente", SqlDbType.VarChar, 10).Value = c.Cliente;
                        comando.Parameters.Add("@nivelAnterior", SqlDbType.VarChar, 10).Value = (object)ReglaNivelClub.Texto(c.NivelAnterior) ?? DBNull.Value;
                        comando.Parameters.Add("@nivelNuevo", SqlDbType.VarChar, 10).Value = (object)ReglaNivelClub.Texto(c.NivelNuevo) ?? DBNull.Value;
                        comando.Parameters.Add("@tipo", SqlDbType.VarChar, 15).Value = c.TipoHistorial;
                        comando.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = usuario;
                        comando.Parameters.Add("@motivo", SqlDbType.NVarChar, 500).Value = (object)Texto(c.Excepcion ? c.MotivoExcepcion : c.MotivoPropuesta, 500) ?? DBNull.Value;
                        comando.Parameters.Add("@propuestaId", SqlDbType.Int).Value = (object)c.PropuestaId ?? DBNull.Value;
                        comando.Parameters.Add("@excepcion", SqlDbType.Bit).Value = c.Excepcion;
                        comando.Parameters.Add("@compras", SqlDbType.Decimal).Value = (object)c.Compras12Meses ?? DBNull.Value;
                        comando.Parameters["@compras"].Precision = 18;
                        comando.Parameters["@compras"].Scale = 2;
                        _ = comando.ExecuteNonQuery();
                    }
                }
                if (c.PropuestaId.HasValue)
                {
                    using (SqlCommand comando = Comando(conexion, SQL_RESOLVER_PROPUESTA, transaccion))
                    {
                        comando.Parameters.Add("@id", SqlDbType.Int).Value = c.PropuestaId.Value;
                        comando.Parameters.Add("@estado", SqlDbType.VarChar, 10).Value = c.EstadoPropuesta;
                        comando.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = usuario;
                        comando.Parameters.Add("@motivo", SqlDbType.NVarChar, 500).Value = (object)Texto(c.MotivoPropuesta, 500) ?? DBNull.Value;
                        _ = comando.ExecuteNonQuery();
                    }
                }
                Rastro(conexion, transaccion, TABLA_RASTRO_CAMBIO,
                    $"{c.Empresa?.Trim()}|{c.Cliente}: {(c.NivelAnterior == NivelClub.Ninguno ? "sin nivel" : c.NivelAnterior.ToString())}",
                    $"{c.Empresa?.Trim()}|{c.Cliente}: {(c.NivelNuevo == NivelClub.Ninguno ? "sin nivel" : c.NivelNuevo.ToString())} ({c.TipoHistorial}" +
                    $"{(c.PropuestaId.HasValue ? ", propuesta " + c.PropuestaId.Value.ToString(CultureInfo.InvariantCulture) + " " + c.EstadoPropuesta : string.Empty)}" +
                    $"{(c.Excepcion ? ", excepción: " + c.MotivoExcepcion : string.Empty)})",
                    usuario);
                if (c.Ensayo)
                {
                    transaccion.Rollback();
                }
                else
                {
                    transaccion.Commit();
                }
                return new ResultadoCambioClub { Hecho = true, Codigo = ResultadoCambioClub.HECHO };
            }
        }

        private static void Rastro(SqlConnection conexion, SqlTransaction transaccion, string tabla, string clave, string detalle, string usuario)
        {
            using (SqlCommand comando = Comando(conexion, SQL_RASTRO, transaccion))
            {
                comando.Parameters.Add("@tabla", SqlDbType.NVarChar, 50).Value = tabla;
                comando.Parameters.Add("@anterior", SqlDbType.NVarChar, -1).Value = (object)clave ?? DBNull.Value;
                comando.Parameters.Add("@nuevo", SqlDbType.NVarChar, -1).Value = (object)detalle ?? DBNull.Value;
                comando.Parameters.Add("@usuario", SqlDbType.NVarChar, 50).Value = (object)usuario ?? DBNull.Value;
                _ = comando.ExecuteNonQuery();
            }
        }

        private static string Texto(string valor, int largo)
        {
            string t = valor?.Trim();
            return string.IsNullOrEmpty(t) ? null : t.Length > largo ? t.Substring(0, largo) : t;
        }

        private static string Cadena(IDataRecord r, string columna)
        {
            object v = r[columna];
            return v == DBNull.Value ? null : Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim();
        }

        private static DateTime? Fecha(IDataRecord r, string columna)
        {
            object v = r[columna];
            return v == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(v, CultureInfo.InvariantCulture);
        }

        private static short? Corto(IDataRecord r, string columna)
        {
            object v = r[columna];
            return v == DBNull.Value ? (short?)null : Convert.ToInt16(v, CultureInfo.InvariantCulture);
        }
    }
}
