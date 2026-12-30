using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Aparatos;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Tests.Infraestructure;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Core.EntityClient;
using System.Data.Entity.Core.Metadata.Edm;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace NestoAPI.Tests.Infrastructure.Aparatos
{
    /// <summary>
    /// NestoAPI#913 (30/12/26): el alta del inmovilizado contra un SQL Server de verdad (LocalDB; sin ella, Inconclusive), con
    /// prdPasarProductoAInmovilizado de producción (30/12/26) y el ALTER de Scripts/Issue913c, y con prdContabilizar y su disparador también de
    /// producción. Son dobles prdExtrProducto, prdInsertarInmovilizadoInicial y las validaciones de fecha y cuenta.
    /// </summary>
    [TestClass]
    public class AltaInmovilizadoLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";

        internal static readonly string[] TABLAS = { "PreContabilidad", "Contabilidad", "PlanCuentas", "Clientes", "Proveedores", "ExtractoCliente", "ExtractoProveedor",
            "CentrosCoste", "Empresas", "ParámetrosIVA", "FormasPago", "Productos", "ExtractoProducto", "PreExtrProducto", "Ubicaciones", "CabAlquileres", "LinPedidoVta",
            "LinPedidoCmp", "Inmovilizados", "ParámetrosUsuario", "Modificaciones" };

        internal static readonly string[] OTRAS = { "Diarios", "ContadoresEmpresa", "CamposNecesarios", "GruposCliente", "GruposProveedor", "TiposApunte", "FallosProvocados",
            "GruposInmovilizado", "Almacenes", "Delegaciones", "Departamentos", "ProductosAlquiler", "NumerosSerie", "EmpresasRelacionadas", "InmovilizadosIniciales" };

        private static string baseDatos;
        private static string motivoSinProbar;
        private static AppDomain dominio;
        private static EjecutorAltaInmovilizadoLocalDb ejecutor;

        internal static string Recurso(string fichero)
        {
            Assembly pruebas = typeof(AltaInmovilizadoLocalDbTests).Assembly;
            using (Stream flujo = pruebas.GetManifestResourceStream(pruebas.GetManifestResourceNames().Single(n => n.EndsWith(fichero, StringComparison.Ordinal))))
            using (var lector = new StreamReader(flujo, Encoding.UTF8))
            {
                return lector.ReadToEnd();
            }
        }

        internal const string SCRIPT_913C = "Issue913c_prdPasarProductoAInmovilizado_GrupoYUsuario.sql";
        internal const string SCRIPT_913D = "Issue913d_prdPasarProductoAInmovilizado_Imputacion.sql";

        /// <summary>El ALTER del script, tal cual (sin USE ni GRANT: la cuenta de la API no existe aquí).</summary>
        internal static string AlterDelScript(string script = SCRIPT_913C)
        {
            string ruta = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "Scripts", script));
            return Regex.Split(File.ReadAllText(ruta), @"^\s*GO\s*$", RegexOptions.Multiline).Single(l => l.TrimStart().StartsWith("ALTER PROCEDURE", StringComparison.Ordinal));
        }

        private static IEnumerable<string> Objetos()
        {
            yield return "CREATE TABLE dbo.FallosProvocados (Que nvarchar(100) NOT NULL)";
            yield return "CREATE TABLE dbo.Diarios (Empresa char(3) NOT NULL, [Número] char(10) NOT NULL, [Descripción] char(50) NULL, Sistema bit NOT NULL, Caja bit NOT NULL, Predefinido bit NOT NULL, Estado smallint NULL)";
            yield return "CREATE TABLE dbo.ContadoresEmpresa (Empresa char(3) NOT NULL, UltAsientoContable int NOT NULL)";
            yield return "CREATE TABLE dbo.CamposNecesarios (CentroCoste bit NOT NULL, Formula varchar(500) NULL)";
            yield return "CREATE TABLE dbo.GruposCliente (Empresa char(3) NOT NULL, [Número] char(3) NOT NULL, CtaVentas char(10) NULL, CtaCartera char(10) NULL, CtaImpagados char(10) NULL)";
            yield return "CREATE TABLE dbo.GruposProveedor (Empresa char(3) NOT NULL, [Número] char(3) NOT NULL, CtaCompras char(10) NULL, CtaCartera char(10) NULL)";
            yield return "CREATE TABLE dbo.TiposApunte ([Número] char(3) NOT NULL, [Descripción] char(50) NULL)";
            yield return "CREATE TABLE dbo.GruposInmovilizado (Empresa char(3) NOT NULL, [Número] char(3) NOT NULL, [Descripción] char(50) NULL, CtaInmovilizado char(10) NULL, CoeficienteLineal decimal(9, 4) NULL, [NºCuotas] smallint NULL)";
            yield return "CREATE TABLE dbo.Almacenes (Empresa char(3) NOT NULL, [Número] char(3) NOT NULL, ControlUbicaciones bit NOT NULL)";
            yield return "CREATE TABLE dbo.Delegaciones (Empresa char(3) NOT NULL, [Número] char(3) NOT NULL, [Descripción] varchar(50) NULL)";
            yield return "CREATE TABLE dbo.Departamentos (Empresa char(3) NOT NULL, [Delegación] char(3) NOT NULL, [Número] char(3) NOT NULL, [Descripción] varchar(50) NULL)";
            yield return "CREATE TABLE dbo.ProductosAlquiler ([Número] char(15) NOT NULL)";
            yield return "CREATE TABLE dbo.NumerosSerie (Producto char(15) NOT NULL, NumSerie varchar(30) NOT NULL)";
            yield return "CREATE TABLE dbo.EmpresasRelacionadas (Empresa char(3) NOT NULL, Enlazada char(3) NOT NULL, Inmovilizados bit NOT NULL)";
            yield return "CREATE TABLE dbo.InmovilizadosIniciales (Empresa char(3) NOT NULL, Inmovilizado char(10) NOT NULL, Fecha datetime NOT NULL, Importe money NOT NULL, Cuota decimal(9, 4) NOT NULL)";
            // SUPUESTO: el procedimiento no pone documento y Contabilidad no admite NULL; en producción funciona, así que habrá un valor por defecto
            // (el EDMX no los trae)
            yield return "ALTER TABLE dbo.PreContabilidad ADD CONSTRAINT DF_Prueba_Documento DEFAULT ('') FOR [Nº Documento]";
            // Fuera del EDMX: Scripts/Issue913b
            yield return "ALTER TABLE dbo.Inmovilizados ADD Producto char(15) NULL, NumeroSerie varchar(30) NULL";
            yield return @"CREATE PROCEDURE dbo.[prdFechaEsVálida] @Empresa char(3), @Fecha datetime, @Tipo int, @Usuario varchar(30) = NULL AS
IF EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = 'fecha') RETURN 0
RETURN 1";
            yield return @"CREATE PROCEDURE dbo.[prdCuentaEsVálida] @Empresa char(3), @Cuenta char(10), @Auto bit AS
IF EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = RTRIM(@Cuenta)) RETURN 0
RETURN 1";
            yield return "CREATE PROCEDURE dbo.prdLiquidar @Empresa char(3), @Origen int, @Destino int, @Usuario varchar(30) = NULL AS RETURN 1";
            yield return "CREATE PROCEDURE dbo.prdLiquidarProv @Empresa char(3), @Origen int, @Destino int AS RETURN 1";
            yield return "CREATE PROCEDURE dbo.prdCopiarCliente @EmpresaOrigen char(3), @EmpresaDestino char(3), @NumCliente char(10) AS RETURN 0";
            yield return @"CREATE PROCEDURE dbo.prdExtrProducto @Empresa char(3), @Diario char(10), @Usuario varchar(30) = NULL AS
BEGIN TRANSACTION
IF EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = 'prdExtrProducto')
BEGIN
    RAISERROR('Se quedaría un stock negativo', 11, 1)
    ROLLBACK
    RETURN -1
END
INSERT INTO dbo.ExtractoProducto (Empresa, [Número], [Almacén], Grupo, Cantidad, Fecha, Texto, [Delegación], [Forma Venta], Diario, Usuario, CentroCoste, Departamento)
SELECT Empresa, [Número], [Almacén], Grupo, Cantidad, Fecha, Texto, [Delegación], [Forma Venta], Diario, ISNULL(@Usuario, SYSTEM_USER), CentroCoste, Departamento FROM dbo.PreExtrProducto WHERE Empresa = @Empresa AND Diario = @Diario
UPDATE u SET Cantidad = u.Cantidad + p.Cantidad FROM dbo.Ubicaciones u INNER JOIN dbo.PreExtrProducto p
    ON p.Empresa = u.Empresa AND p.[Número] = u.[Número] AND p.[Almacén] = u.[Almacén] AND p.Pasillo = u.Pasillo AND p.Fila = u.Fila AND p.Columna = u.Columna WHERE p.Diario = @Diario
DELETE FROM dbo.PreExtrProducto WHERE Empresa = @Empresa AND Diario = @Diario
COMMIT TRANSACTION
RETURN 1";
            yield return @"CREATE PROCEDURE dbo.prdInsertarInmovilizadoInicial @Empresa char(3), @Inmovilizado char(10), @Fecha datetime, @Importe money, @Cuota decimal(5, 4), @Amortizado money, @FechaAmortizacion datetime AS
INSERT INTO dbo.InmovilizadosIniciales VALUES (@Empresa, @Inmovilizado, @Fecha, @Importe, @Cuota)
RETURN 1";
            yield return @"CREATE TRIGGER dbo.trgPruebaModificaciones ON dbo.Modificaciones AFTER INSERT AS
IF EXISTS (SELECT 1 FROM dbo.FallosProvocados f INNER JOIN inserted i ON i.Tabla = f.Que) RAISERROR('Fallo provocado al apuntar el rastro', 16, 1)";
            yield return Recurso("trgPreContUpd_produccion.sql");
            yield return Recurso("prdContabilizar_produccion.sql");
            yield return Recurso("prdPasarProductoAInmovilizado_produccion.sql");
        }

        [ClassInitialize]
        public static void CrearBase(TestContext contextoPrueba)
        {
            string proveedor = new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "EntityFramework.SqlServer.dll"),
                Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "NestoAPI", "bin", "EntityFramework.SqlServer.dll"))
            }.FirstOrDefault(File.Exists);
            if (proveedor == null)
            {
                motivoSinProbar = "No se encuentra EntityFramework.SqlServer.dll (hay que compilar NestoAPI antes).";
                return;
            }
            string nueva = "NestoApiTest_AltaInm_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                Ejecutar("master", $"CREATE DATABASE [{nueva}] COLLATE Modern_Spanish_CI_AI");
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se puede probar contra SQL de verdad: " + ex.Message;
                return;
            }
            baseDatos = nueva;
            XDocument ssdl = EsquemaDesdeSsdl.Leer();
            foreach (string sql in TABLAS.Select(t => EsquemaDesdeSsdl.CrearTabla(ssdl, t)).Concat(Objetos()))
            {
                Ejecutar(baseDatos, sql);
            }
            var setup = new AppDomainSetup
            {
                ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
                ConfigurationFile = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile
            };
            dominio = AppDomain.CreateDomain("AltaInmovilizadoLocalDb", null, setup);
            ejecutor = (EjecutorAltaInmovilizadoLocalDb)dominio.CreateInstanceAndUnwrap(
                typeof(EjecutorAltaInmovilizadoLocalDb).Assembly.FullName, typeof(EjecutorAltaInmovilizadoLocalDb).FullName);
            ejecutor.Preparar(SERVIDOR + ";Initial Catalog=" + baseDatos, proveedor);
        }

        [ClassCleanup]
        public static void BorrarBase()
        {
            if (dominio != null)
            {
                AppDomain.Unload(dominio);
            }
            if (baseDatos != null)
            {
                SqlConnection.ClearAllPools();
                Ejecutar("master", $"ALTER DATABASE [{baseDatos}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{baseDatos}]");
            }
        }

        private static void Ejecutar(string catalogo, string sql)
        {
            using (var conexion = new SqlConnection(SERVIDOR + ";Initial Catalog=" + catalogo))
            using (var comando = new SqlCommand(sql, conexion))
            {
                conexion.Open();
                _ = comando.ExecuteNonQuery();
            }
        }

        private static void Escenario(string nombre)
        {
            if (motivoSinProbar != null)
            {
                Assert.Inconclusive(motivoSinProbar);
            }
            string fallo = ejecutor.Escenario(nombre);
            if (!string.IsNullOrEmpty(fallo))
            {
                Assert.Fail(fallo);
            }
        }

        [TestMethod]
        public void Crear_A12Meses_StockFichaAmortizacionAsientoEnlaceYRastro() => Escenario(nameof(Crear_A12Meses_StockFichaAmortizacionAsientoEnlaceYRastro));

        [TestMethod]
        public void Crear_SinUbicaciones_SerieConfirmadaAMano() => Escenario(nameof(Crear_SinUbicaciones_SerieConfirmadaAMano));

        [TestMethod]
        public void Crear_DesdeReina_SinRegistroNiCliente() => Escenario(nameof(Crear_DesdeReina_SinRegistroNiCliente));

        [TestMethod]
        public void Ensayo_NoEscribeNada() => Escenario(nameof(Ensayo_NoEscribeNada));

        [TestMethod]
        public void SinElScript_503YNoEscribeNada() => Escenario(nameof(SinElScript_503YNoEscribeNada));

        [TestMethod]
        public void ElScript_NoCambiaNadaParaNestoViejo() => Escenario(nameof(ElScript_NoCambiaNadaParaNestoViejo));

        [TestMethod]
        public void ElScript913d_NoCambiaNadaSinSusParametros() => Escenario(nameof(ElScript913d_NoCambiaNadaSinSusParametros));

        [TestMethod]
        public void ConElScript913d_AsientoYExtractoConLaImputacion() => Escenario(nameof(ConElScript913d_AsientoYExtractoConLaImputacion));

        [TestMethod]
        public void FallaElStock_NoQuedaNada() => Escenario(nameof(FallaElStock_NoQuedaNada));

        [TestMethod]
        public void FallaElAsiento_NoQuedaNada() => Escenario(nameof(FallaElAsiento_NoQuedaNada));

        [TestMethod]
        public void FallaElEnlace_NoQuedaNada() => Escenario(nameof(FallaElEnlace_NoQuedaNada));

        [TestMethod]
        public void FallaElRastroFinal_NoQuedaNada() => Escenario(nameof(FallaElRastroFinal_NoQuedaNada));

        [TestMethod]
        public void LaMismaSerieDosVeces_LaSegunda409() => Escenario(nameof(LaMismaSerieDosVeces_LaSegunda409));

        [TestMethod]
        public void Leer_CandidatosGruposYAvisosPorCliente() => Escenario(nameof(Leer_CandidatosGruposYAvisosPorCliente));
    }

    /// <summary>Lo que corre dentro del AppDomain aparte: el NVEntities de verdad contra la base de prueba.</summary>
    public sealed class EjecutorAltaInmovilizadoLocalDb : MarshalByRefObject
    {
        private sealed class ConfiguracionProveedor : DbConfiguration
        {
            public ConfiguracionProveedor(Assembly proveedor)
            {
                Type tipo = proveedor.GetType("System.Data.Entity.SqlServer.SqlProviderServices", true);
                SetProviderServices("System.Data.SqlClient", (System.Data.Entity.Core.Common.DbProviderServices)tipo.GetProperty("Instance").GetValue(null));
            }
        }

        private string cadena;
        private MetadataWorkspace metadatos;

        public override object InitializeLifetimeService() => null;

        public void Preparar(string cadenaConexion, string rutaProveedor)
        {
            cadena = cadenaConexion;
            DbConfiguration.SetConfiguration(new ConfiguracionProveedor(Assembly.LoadFrom(rutaProveedor)));
            Database.SetInitializer<NVEntities>(null);
            metadatos = new MetadataWorkspace(
                new[] { "res://*/Models.NestoEntities.csdl", "res://*/Models.NestoEntities.ssdl", "res://*/Models.NestoEntities.msl" },
                new[] { typeof(NVEntities).Assembly });
            UnidadDeTrabajo.Registrador = e => { };
        }

        private NVEntities Contexto()
        {
            var db = new NVEntities(new EntityConnection(metadatos, new SqlConnection(cadena), true), true);
            db.Configuration.LazyLoadingEnabled = false;
            db.Configuration.ProxyCreationEnabled = false;
            return db;
        }

        /// <summary>"" si va bien; si no, el motivo.</summary>
        public string Escenario(string nombre)
        {
            try
            {
                foreach (string tabla in AltaInmovilizadoLocalDbTests.TABLAS.Concat(AltaInmovilizadoLocalDbTests.OTRAS))
                {
                    Sql($"DELETE FROM dbo.[{tabla}]");
                }
                Sql(AltaInmovilizadoLocalDbTests.AlterDelScript());
                Datos();
                object r = GetType().GetMethod(nombre, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(this, null);
                if (r is Task t)
                {
                    t.GetAwaiter().GetResult();
                }
                return string.Empty;
            }
            catch (TargetInvocationException ex)
            {
                return ex.InnerException?.ToString();
            }
            catch (Exception ex)
            {
                return ex.ToString();
            }
        }

        // ---- utilidades (por OTRA conexión: lo confirmado) ----

        private void Sql(string sql) => _ = Valor(sql);

        private object Valor(string sql)
        {
            using (var conexion = new SqlConnection(cadena))
            using (var comando = new SqlCommand(sql, conexion))
            {
                conexion.Open();
                object v = comando.ExecuteScalar();
                return v is DBNull ? null : v;
            }
        }

        private int Contar(string sql) => Convert.ToInt32(Valor(sql), CultureInfo.InvariantCulture);

        private string Texto(string sql) => Valor(sql)?.ToString().Trim();

        private void Datos()
        {
            Sql("INSERT INTO dbo.Empresas ([Número], LongitudCuenta, ctaTrabajosRealizados) VALUES ('1', 8, '73200000')");
            Sql("INSERT INTO dbo.ContadoresEmpresa VALUES ('1', 1000)");
            Sql("INSERT INTO dbo.Diarios VALUES ('1', '_AltaInmov', 'Altas de inmovilizado', 1, 0, 0, 0)");
            Sql("INSERT INTO dbo.PlanCuentas (Empresa, [Nº Cuenta], Concepto, Estado) VALUES ('1', '22300001', 'Herramientas', 0), ('1', '22300003', 'Aparatos 12', 0), ('1', '73200000', 'Trabajos', 0)");
            Sql(@"INSERT INTO dbo.GruposInmovilizado VALUES ('1', '019', 'Herramientas y útiles', '22300001', 0.3, 40), ('1', '020', 'Aparatos 24 meses', '22300002', 0.5, 24),
                ('1', '021', 'Aparatos 12 meses', '22300003', 1, 12), ('1', '001', '* Antiguo', '22300009', 1, 12), ('1', '002', 'Sin cuenta', NULL, 1, 12)");
            Sql("INSERT INTO dbo.Almacenes VALUES ('1', 'ALG', 1), ('1', 'ALC', 0)");
            Sql("INSERT INTO dbo.Delegaciones VALUES ('1', 'ALG', 'Algete'), ('1', 'ALC', 'Alcobendas')");
            Sql("INSERT INTO dbo.Departamentos VALUES ('1', 'ALG', 'ADM', 'Administración'), ('1', 'REI', 'TIE', 'Tienda')");
            Sql("INSERT INTO dbo.CentrosCoste (Empresa, [Número], [Descripción], [Delegación], Departamento, Estado) VALUES ('1', 'CA', 'Central', 'ALG', 'ADM', 0), ('1', 'XX', 'Anulado', 'ALG', 'ADM', -1)");
            Sql("INSERT INTO dbo.Productos (Empresa, [Número], Nombre, Grupo, PrecioMedio) VALUES ('1', '40252', 'DEPILADOR ELÉCTRICO DEPIBLEND', 'APA', 250.50)");
            Sql(@"INSERT INTO dbo.ExtractoProducto (Empresa, [Número], [Almacén], Grupo, Cantidad) VALUES ('1', '40252', 'ALG', 'APA', 2), ('3', '40252', 'ALG', 'APA', 1), ('1', '40252', 'ALC', 'APA', 1)");
            Sql("INSERT INTO dbo.Ubicaciones (Empresa, [Número], [Almacén], Pasillo, Fila, Columna, Cantidad, Estado) VALUES ('1', '40252', 'ALG', '008', '001', '004', 2, 0)");
            Sql(@"INSERT INTO dbo.LinPedidoCmp (Empresa, [Número], Producto, NumSerie, Cantidad, Estado, [FechaRecepción], [NºProveedor], Contacto, [Almacén]) VALUES
                ('1', 220001, '40252', '101266', 1, 4, '20261001', '433', '0', 'ALG'), ('1', 220001, '40252', '99236', 1, 4, '20261001', '433', '0', 'ALG')");
            Sql("INSERT INTO dbo.Proveedores (Empresa, [Número], Contacto, Nombre) VALUES ('1', '433', '0', 'Depil')");
            Sql("INSERT INTO dbo.CabAlquileres (Empresa, Cliente, Contacto, Producto, NumeroSerie, Cuotas) VALUES ('1', '15191', '0', '40252', '101266', 12)");
            Sql("INSERT INTO dbo.Inmovilizados (Empresa, [Número], [Descripción], Grupo, Estado) VALUES ('1', '1828', 'MESA', '019', 0)");
        }

        private async Task<ResultadoAltaInmovilizadoDTO> Crear(PeticionAltaInmovilizadoDTO peticion, bool ensayo = false)
        {
            using (NVEntities db = Contexto())
            {
                return await new ServicioAltaInmovilizado(new LectorAparatosSql(db), new LectorAltaInmovilizadoSql(db), new EscritorAltaInmovilizadoSql(db)).Crear(peticion, ensayo, "NUEVAVISION\\Paloma");
            }
        }

        private static PeticionAltaInmovilizadoDTO Peticion() => new PeticionAltaInmovilizadoDTO { Producto = "40252", NumeroSerie = "101266", Almacen = "ALG", CentroCoste = "CA", Meses = 12 };

        private void NoQuedaNada()
        {
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Inmovilizados"));
            Assert.AreEqual(4, Contar("SELECT SUM(Cantidad) FROM dbo.ExtractoProducto"));
            Assert.AreEqual(2, Contar("SELECT Cantidad FROM dbo.Ubicaciones"));
            foreach (string tabla in new[] { "PreExtrProducto", "PreContabilidad", "Contabilidad", "InmovilizadosIniciales", "Modificaciones" })
            {
                Assert.AreEqual(0, Contar($"SELECT COUNT(*) FROM dbo.{tabla}"), tabla);
            }
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.CabAlquileres WHERE Inmovilizado IS NOT NULL"));
        }

        private async Task<NestoBusinessException> Rechaza(PeticionAltaInmovilizadoDTO peticion)
        {
            try
            {
                _ = await Crear(peticion);
            }
            catch (NestoBusinessException ex)
            {
                return ex;
            }
            throw new AssertFailedException("Tenía que rechazarlo.");
        }

        private async Task Crear_A12Meses_StockFichaAmortizacionAsientoEnlaceYRastro()
        {
            ResultadoAltaInmovilizadoDTO r = await Crear(Peticion());

            Assert.IsFalse(r.Ensayo);
            Assert.AreEqual("1829", r.Inmovilizado);
            Assert.AreEqual("I/1829", r.Codigo);
            Assert.AreEqual("DEPILADOR ELÉCTRICO DEPIBLEND ref.40252 n/s 101266|40252|101266|021|ALG|CA|0",
                Texto("SELECT RTRIM([Descripción]) + '|' + RTRIM(Producto) + '|' + NumeroSerie + '|' + Grupo + '|' + RTRIM([Delegación]) + '|' + RTRIM(CentroCoste) + '|' + CAST(Estado AS varchar) FROM dbo.Inmovilizados WHERE [Número] = '1829'"));
            Assert.AreEqual(3, Contar("SELECT SUM(Cantidad) FROM dbo.ExtractoProducto"));
            Assert.AreEqual("Paso de producto a inmovilizado 1829|ALG", Texto("SELECT RTRIM(Texto) + '|' + RTRIM([Delegación]) FROM dbo.ExtractoProducto WHERE Cantidad = -1"),
                "Paloma no tiene DelegaciónDefecto: la del inmovilizado");
            Assert.AreEqual(1, Contar("SELECT Cantidad FROM dbo.Ubicaciones"));
            Assert.AreEqual("1.0000", Texto("SELECT CONVERT(varchar, Cuota) FROM dbo.InmovilizadosIniciales"), "El coeficiente del 021, no el del 019");
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.InmovilizadosIniciales WHERE Fecha = CAST(GETDATE() AS date)"), "La fecha, al derecho");
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Contabilidad WHERE [Nº Cuenta] = '22300003' AND Debe = 250.50"));
            // prdContabilizar solo hace caso a @Usuario con una cuenta de máquina («…$», la de la API); aquí quien conecta es una persona
            Assert.AreEqual("NUEVAVISION\\Paloma", Texto("SELECT Usuario FROM dbo.ExtractoProducto WHERE Cantidad = -1"));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Contabilidad WHERE [Nº Cuenta] = '73200000' AND Haber = 250.50"));
            Assert.AreEqual("1829", Texto("SELECT Inmovilizado FROM dbo.CabAlquileres"));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Modificaciones WHERE Tabla = 'InmovilizadoAlta' AND Nuevo LIKE '%\"SerieNoConocidaConfirmada\":false%'"));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Modificaciones WHERE Tabla = 'CabAlquileres'"));
        }

        private async Task Crear_SinUbicaciones_SerieConfirmadaAMano()
        {
            Sql("INSERT INTO dbo.[ParámetrosUsuario] (Empresa, Usuario, Clave, Valor) VALUES ('1', 'Paloma', 'DelegaciónDefecto', 'REI')");
            PeticionAltaInmovilizadoDTO peticion = Peticion();
            peticion.Almacen = "ALC"; peticion.NumeroSerie = "NUEVA-1"; peticion.Grupo = "019"; peticion.Meses = null;
            Assert.AreEqual(CodigosAltaInmovilizado.SERIE_NO_CONOCIDA, (await Rechaza(peticion)).GetErrorCode());
            NoQuedaNada();
            peticion.ConfirmarSerieNoConocida = true;
            ResultadoAltaInmovilizadoDTO r = await Crear(peticion);
            Assert.AreEqual("NUEVA-1", Texto($"SELECT NumeroSerie FROM dbo.Inmovilizados WHERE [Número] = '{r.Inmovilizado}'"));
            Assert.AreEqual(0, Contar("SELECT SUM(Cantidad) FROM dbo.ExtractoProducto WHERE [Almacén] = 'ALC'"));
            Assert.AreEqual("REI", Texto("SELECT [Delegación] FROM dbo.ExtractoProducto WHERE Cantidad = -1"), "La DelegaciónDefecto de quien lo pide");
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Contabilidad WHERE [Nº Cuenta] = '22300001'"));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Modificaciones WHERE Nuevo LIKE '%\"SerieNoConocidaConfirmada\":true%'"));
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.CabAlquileres WHERE Inmovilizado IS NOT NULL"));
        }

        /// <summary>El de exposición de una tienda: solo producto, serie y almacén. Lo demás, por defecto.</summary>
        private async Task Crear_DesdeReina_SinRegistroNiCliente()
        {
            Sql("DELETE FROM dbo.CabAlquileres");
            Sql("INSERT INTO dbo.Almacenes VALUES ('1', 'REI', 0)");
            Sql("INSERT INTO dbo.Delegaciones VALUES ('1', 'REI', 'Reina')");
            Sql("INSERT INTO dbo.ExtractoProducto (Empresa, [Número], [Almacén], Grupo, Cantidad) VALUES ('1', '40252', 'REI', 'APA', 1)");
            Sql(@"INSERT INTO dbo.LinPedidoCmp (Empresa, [Número], Producto, NumSerie, Cantidad, Estado, [FechaRecepción], [NºProveedor], Contacto, [Almacén]) VALUES
                ('1', 220002, '40252', 'EXPO-1', 1, 4, '20261002', '433', '0', 'REI')");

            ResultadoAltaInmovilizadoDTO r = await Crear(new PeticionAltaInmovilizadoDTO { Producto = "40252", NumeroSerie = "EXPO-1", Almacen = "REI" });

            Assert.IsNull(r.Registro);
            Assert.AreEqual("EXPO-1|019|REI|CA", Texto($"SELECT NumeroSerie + '|' + Grupo + '|' + RTRIM([Delegación]) + '|' + RTRIM(CentroCoste) FROM dbo.Inmovilizados WHERE [Número] = '{r.Inmovilizado}'"));
            Assert.AreEqual("REI|REI", Texto("SELECT RTRIM([Almacén]) + '|' + RTRIM([Delegación]) FROM dbo.ExtractoProducto WHERE Cantidad = -1"));
            Assert.AreEqual(0, Contar("SELECT SUM(Cantidad) FROM dbo.ExtractoProducto WHERE [Almacén] = 'REI'"));
            Assert.AreEqual(3, Contar("SELECT SUM(Cantidad) FROM dbo.ExtractoProducto WHERE [Almacén] = 'ALG'"));
            Assert.AreEqual(2, Contar("SELECT Cantidad FROM dbo.Ubicaciones"));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Contabilidad WHERE [Nº Cuenta] = '22300001' AND Debe = 250.50"));
        }

        private async Task Ensayo_NoEscribeNada()
        {
            ResultadoAltaInmovilizadoDTO r = await Crear(Peticion(), ensayo: true);
            Assert.IsTrue(r.Ensayo && r.SePuedeCrear);
            Assert.AreEqual("008-001-004", r.Hueco);
            NoQuedaNada();
        }

        private void PonerElDeProduccion()
        {
            Sql("DROP PROCEDURE dbo.prdPasarProductoAInmovilizado");
            Sql(AltaInmovilizadoLocalDbTests.Recurso("prdPasarProductoAInmovilizado_produccion.sql"));
        }

        private async Task SinElScript_503YNoEscribeNada()
        {
            PonerElDeProduccion();
            Assert.IsFalse((await Crear(Peticion(), ensayo: true)).SePuedeCrear);
            NestoBusinessException ex = await Rechaza(Peticion());
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
            NoQuedaNada();
        }

        /// <summary>La llamada de Nesto viejo (ocho parámetros), con el de producción y con el del script: las mismas filas.</summary>
        private void ElScript_NoCambiaNadaParaNestoViejo()
        {
            string Llamar()
            {
                // Nesto viejo: cada persona, con su usuario de Windows y su delegación
                Sql("INSERT INTO dbo.[ParámetrosUsuario] (Empresa, Usuario, Clave, Valor) VALUES ('1', STUFF(SYSTEM_USER, 1, PATINDEX('%\\%', SYSTEM_USER), ''), 'DelegaciónDefecto', 'ALG')");
                Sql("SET DATEFORMAT dmy; EXEC dbo.prdPasarProductoAInmovilizado '1', '40252', 'ALG', 'ALC', 'CA', '008', '001', '004'");
                return Texto(@"SELECT (SELECT RTRIM([Número]) + RTRIM([Descripción]) + Grupo + RTRIM([Delegación]) + RTRIM(CentroCoste) FROM dbo.Inmovilizados WHERE [Número] <> '1828')
                    + (SELECT RTRIM(Texto) + ISNULL(RTRIM([Delegación]), '(null)') + Usuario FROM dbo.ExtractoProducto WHERE Cantidad = -1)
                    + (SELECT CONVERT(varchar, Fecha, 112) + CONVERT(varchar, Importe) + CONVERT(varchar, Cuota) FROM dbo.InmovilizadosIniciales)
                    + (SELECT RTRIM([Nº Cuenta]) + RTRIM(Concepto) + CONVERT(varchar, Debe) + ISNULL(RTRIM([Delegación]), '(null)') + Usuario FROM dbo.Contabilidad WHERE Debe > 0)");
            }
            string conElScript = Llamar();
            StringAssert.Contains(conElScript, "019");
            foreach (string tabla in AltaInmovilizadoLocalDbTests.TABLAS.Concat(AltaInmovilizadoLocalDbTests.OTRAS))
            {
                Sql($"DELETE FROM dbo.[{tabla}]");
            }
            Datos();
            PonerElDeProduccion();
            Assert.AreEqual(Llamar(), conElScript);
        }

        /// <summary>Ocho parámetros (Nesto viejo) y diez (la API de antes), con almacén de ubicaciones y sin ellas: con Issue913c y con Issue913d, las mismas filas ENTERAS.</summary>
        private void ElScript913d_NoCambiaNadaSinSusParametros()
        {
            const string OCHO = "EXEC dbo.prdPasarProductoAInmovilizado '1', '40252', 'ALG', 'ALC', 'CA', '008', '001', '004'";
            const string DIEZ = "EXEC dbo.prdPasarProductoAInmovilizado '1', '40252', 'ALC', 'ALC', 'CA', NULL, NULL, NULL, @Grupo = '021', @UsuarioApi = 'NUEVAVISION\\Paloma'";
            string Filas(string tabla, string donde, params string[] sin)
            {
                // Todas las columnas salvo las que cambian solas de una vez a otra
                string columnas = Texto($@"SELECT (SELECT '+ ''|'' + ISNULL(CONVERT(varchar(100), ' + QUOTENAME(c.name) + '), ''(null)'')' FROM sys.columns c
                    WHERE c.object_id = OBJECT_ID('dbo.{tabla}') AND c.name NOT IN ({string.Join(", ", sin.Concat(new[] { "-" }).Select(s => $"'{s}'"))}) ORDER BY c.column_id FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)')");
                return Texto($"SELECT (SELECT ''{columnas} + CHAR(10) FROM dbo.{tabla} WHERE {donde} ORDER BY 1 FOR XML PATH(''))");
            }
            string Llamar(string llamada, string script)
            {
                foreach (string tabla in AltaInmovilizadoLocalDbTests.TABLAS.Concat(AltaInmovilizadoLocalDbTests.OTRAS))
                {
                    Sql($"DELETE FROM dbo.[{tabla}]");
                }
                Datos();
                Sql(AltaInmovilizadoLocalDbTests.AlterDelScript(script));
                foreach (string usuario in new[] { "STUFF(SYSTEM_USER, 1, PATINDEX('%\\%', SYSTEM_USER), '')", "'Paloma'" })
                {
                    Sql($"INSERT INTO dbo.[ParámetrosUsuario] (Empresa, Usuario, Clave, Valor) VALUES ('1', {usuario}, 'DelegaciónDefecto', 'ALG')");
                }
                Sql("SET DATEFORMAT dmy; " + llamada);
                return Filas("Inmovilizados", "[Número] <> '1828'", "FechaCreación", "FechaModificación") + Filas("ExtractoProducto", "Cantidad = -1", "Nº Orden", "Fecha Modificación")
                    + Filas("InmovilizadosIniciales", "1 = 1") + Filas("Contabilidad", "1 = 1", "Nº Orden", "Fecha Modificación");
            }
            foreach (string llamada in new[] { OCHO, DIEZ })
            {
                string antes = Llamar(llamada, AltaInmovilizadoLocalDbTests.SCRIPT_913C);
                StringAssert.Contains(antes, "Paso de producto a inmovilizado");
                StringAssert.Contains(antes, "73200000");
                Assert.AreEqual(antes, Llamar(llamada, AltaInmovilizadoLocalDbTests.SCRIPT_913D));
            }
        }

        /// <summary>Alguien de Algete inmoviliza el aparato que está en Reina: con el script, los dos dicen REI y el ADM del centro CA, aunque REI no tenga ese departamento.</summary>
        private async Task ConElScript913d_AsientoYExtractoConLaImputacion()
        {
            Sql("INSERT INTO dbo.[ParámetrosUsuario] (Empresa, Usuario, Clave, Valor) VALUES ('1', 'Paloma', 'DelegaciónDefecto', 'ALG')");
            Sql("INSERT INTO dbo.Almacenes VALUES ('1', 'REI', 0)");
            Sql("INSERT INTO dbo.Delegaciones VALUES ('1', 'REI', 'Reina')");
            Sql("INSERT INTO dbo.ExtractoProducto (Empresa, [Número], [Almacén], Grupo, Cantidad) VALUES ('1', '40252', 'REI', 'APA', 2)");
            var peticion = new PeticionAltaInmovilizadoDTO { Producto = "40252", NumeroSerie = "99236", Almacen = "REI" };
            const string APUNTES = "SELECT (SELECT RTRIM([Nº Cuenta]) + ' ' + ISNULL([Delegación], '-') + ' ' + ISNULL(CAST(RTRIM(CentroCoste) AS varchar(3)), '-') + ' ' + ISNULL(CAST(RTRIM(Departamento) AS varchar(3)), '-') + ';' FROM dbo.Contabilidad ORDER BY [Nº Cuenta] FOR XML PATH(''))";
            const string EXTRACTO = "SELECT TOP 1 [Delegación] + ' ' + ISNULL(CAST(RTRIM(CentroCoste) AS varchar(3)), '-') + ' ' + ISNULL(CAST(RTRIM(Departamento) AS varchar(3)), '-') FROM dbo.ExtractoProducto WHERE Cantidad = -1 ORDER BY [Nº Orden] DESC";

            ResultadoAltaInmovilizadoDTO sinScript = await Crear(peticion);
            CollectionAssert.Contains(sinScript.Avisos, ReglaAltaInmovilizado.SIN_IMPUTACION);
            Assert.AreEqual("ALG - -", Texto(EXTRACTO));
            Assert.AreEqual("22300001 ALG - -;73200000 ALG - -;", Texto(APUNTES));

            Sql("DELETE FROM dbo.Contabilidad");
            Sql(AltaInmovilizadoLocalDbTests.AlterDelScript(AltaInmovilizadoLocalDbTests.SCRIPT_913D));
            peticion.NumeroSerie = "101266";
            ResultadoAltaInmovilizadoDTO r = await Crear(peticion);
            Assert.IsTrue(r.ImputaElAsiento);
            Assert.AreEqual("REI CA ADM", Texto(EXTRACTO));
            Assert.AreEqual("22300001 REI CA ADM;73200000 REI CA ADM;", Texto(APUNTES));
            Assert.AreEqual("REI", Texto($"SELECT [Delegación] FROM dbo.Inmovilizados WHERE [Número] = '{r.Inmovilizado}'"));

            // Con ubicaciones, y la delegación cambiada a mano
            Sql("DELETE FROM dbo.Contabilidad");
            r = await Crear(new PeticionAltaInmovilizadoDTO { Producto = "40252", NumeroSerie = "OTRA-1", ConfirmarSerieNoConocida = true, Almacen = "ALG", Delegacion = "REI" });
            Assert.AreEqual("REI CA ADM", Texto(EXTRACTO));
            Assert.AreEqual("22300001 REI CA ADM;73200000 REI CA ADM;", Texto(APUNTES));
        }

        private async Task FallaElStock_NoQuedaNada()
        {
            Sql("INSERT INTO dbo.FallosProvocados VALUES ('prdExtrProducto')");
            NestoBusinessException ex = await Rechaza(Peticion());
            Assert.AreEqual(CodigosAltaInmovilizado.FALLO, ex.GetErrorCode());
            StringAssert.Contains(ex.Message, "stock negativo");
            NoQuedaNada();
        }

        private async Task FallaElAsiento_NoQuedaNada()
        {
            Sql("INSERT INTO dbo.FallosProvocados VALUES ('22300003')");
            Assert.AreEqual(HttpStatusCode.Conflict, (await Rechaza(Peticion())).StatusCode);
            NoQuedaNada();
        }

        private async Task FallaElEnlace_NoQuedaNada()
        {
            Sql("INSERT INTO dbo.FallosProvocados VALUES ('CabAlquileres')");
            await FallaYNoQuedaNada();
        }

        private async Task FallaElRastroFinal_NoQuedaNada()
        {
            Sql("INSERT INTO dbo.FallosProvocados VALUES ('InmovilizadoAlta')");
            await FallaYNoQuedaNada();
        }

        private async Task FallaYNoQuedaNada()
        {
            try
            {
                _ = await Crear(Peticion());
            }
            catch (SqlException)
            {
                NoQuedaNada();
                return;
            }
            Assert.Fail("Tenía que fallar.");
        }

        private async Task LaMismaSerieDosVeces_LaSegunda409()
        {
            _ = await Crear(Peticion());
            NestoBusinessException ex = await Rechaza(Peticion());
            Assert.AreEqual(CodigosAltaInmovilizado.SERIE_EN_OTRO, ex.GetErrorCode());
            StringAssert.Contains(ex.Message, "1829");
            Assert.AreEqual(2, Contar("SELECT COUNT(*) FROM dbo.Inmovilizados"));
            PeticionAltaInmovilizadoDTO otra = Peticion();
            otra.NumeroSerie = "99236";
            Assert.AreEqual("1830", (await Crear(otra)).Inmovilizado);
        }

        private async Task Leer_CandidatosGruposYAvisosPorCliente()
        {
            Sql("UPDATE dbo.CabAlquileres SET Inmovilizado = '1828'");
            Sql("INSERT INTO dbo.CabAlquileres (Empresa, Cliente, Contacto, Producto, NumeroSerie, Inmovilizado) VALUES ('1', '22222', '0', '40252', '99236', '1822')");
            Sql("UPDATE dbo.Inmovilizados SET [Descripción] = 'DEPILADOR ELÉCTRICO DEPIBLEND ref.40252 n/s 101266'");
            Sql("INSERT INTO dbo.Inmovilizados (Empresa, [Número], [Descripción], Grupo, Estado) VALUES ('1', '1822', 'DEPILADOR ELÉCTRICO DEPIBLEND ref.40252 n/s 101266', '019', 0)");
            using (NVEntities db = Contexto())
            {
                var servicio = new ServicioAltaInmovilizado(new LectorAparatosSql(db), new LectorAltaInmovilizadoSql(db), new EscritorAltaInmovilizadoSql(db));
                CandidatosInmovilizadoDTO c = await servicio.Candidatos("40252", null);
                Assert.AreEqual(0, c.Series.Count, "La 101266 está en un inmovilizado y la 99236 tiene ya uno en su registro");
                Assert.AreEqual(3, c.Stock.Single(s => s.Almacen == "ALG").Cantidad);
                Assert.AreEqual("008-001-004", c.Stock.Single(s => s.Almacen == "ALG").Huecos.Single().Texto);
                GruposAltaInmovilizadoDTO g = await servicio.Grupos(24);
                Assert.AreEqual("020", g.GrupoPropuesto);
                CollectionAssert.AreEqual(new[] { "019", "020", "021" }, g.Grupos.Select(x => x.Numero).ToList());
                Assert.AreEqual("CA", g.CentrosCoste.Single().Codigo);
                Assert.AreEqual("ADM", g.DepartamentoPropuesto);
                Assert.AreEqual(2, g.Delegaciones.Count);

                List<AvisosRegistroAparatoDTO> avisos = ReglaAvisosAparatos.Calcular(await new LectorAparatosSql(db).Leer(new FiltroAparatos { Cliente = "22222" }), "22222");
                List<MotivoDescuadreAparato> motivos = avisos.Single().Avisos.Select(a => a.Motivo).ToList();
                CollectionAssert.IsSubsetOf(new[] { MotivoDescuadreAparato.SerieRepetidaEnInmovilizado, MotivoDescuadreAparato.SerieNoCoincideConInmovilizado }, motivos,
                    "El otro registro es de otro cliente, pero se lee para comparar");
            }
        }
    }
}
