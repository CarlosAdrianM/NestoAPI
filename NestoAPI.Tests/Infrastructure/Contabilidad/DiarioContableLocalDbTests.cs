using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Contabilidad.Diario;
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
using System.Threading.Tasks;
using System.Xml.Linq;

namespace NestoAPI.Tests.Infrastructure.Contabilidad
{
    /// <summary>
    /// Nesto#669: el diario contable contra un SQL Server de verdad (LocalDB; sin ella, Inconclusive), con prdContabilizar y el disparador
    /// trgPreContUpd COPIADOS TAL CUAL de producción (29/12/26) y el CHECK de debe y haber. Son dobles prdFechaEsVálida, prdCuentaEsVálida,
    /// prdLiquidar, prdLiquidarProv y prdCopiarCliente. EF en un AppDomain aparte, como <see cref="CaminosTodoONadaLocalDbTests"/>.
    /// </summary>
    [TestClass]
    public class DiarioContableLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";

        internal static readonly string[] TABLAS = { "PreContabilidad", "Contabilidad", "PlanCuentas", "Clientes", "Proveedores", "ExtractoCliente",
            "ExtractoProveedor", "CentrosCoste", "Empresas", "ParámetrosIVA", "FormasPago" };

        internal static readonly string[] OTRAS = { "Diarios", "ContadoresEmpresa", "CamposNecesarios", "GruposCliente", "GruposProveedor", "TiposApunte", "FallosProvocados" };

        private static string baseDatos;
        private static string motivoSinProbar;
        private static AppDomain dominio;
        private static EjecutorDiarioContableLocalDb ejecutor;

        private static string DeProduccion(string fichero)
        {
            Assembly pruebas = typeof(DiarioContableLocalDbTests).Assembly;
            using (Stream flujo = pruebas.GetManifestResourceStream(pruebas.GetManifestResourceNames().Single(n => n.EndsWith(fichero, StringComparison.Ordinal))))
            using (var lector = new StreamReader(flujo, Encoding.UTF8))
            {
                return lector.ReadToEnd();
            }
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
            yield return "ALTER TABLE dbo.PreContabilidad ADD CONSTRAINT CK_PreContabilidad CHECK (not([debe] <> 0 and [haber] <> 0))";
            yield return @"CREATE PROCEDURE dbo.[prdFechaEsVálida] @Empresa char(3), @Fecha datetime, @Tipo int, @Usuario varchar(30) = NULL AS
IF EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = 'fecha') RETURN 0
RETURN 1";
            yield return @"CREATE PROCEDURE dbo.[prdCuentaEsVálida] @Empresa char(3), @Cuenta char(10), @Auto bit AS
IF EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = RTRIM(@Cuenta)) RETURN 0
RETURN 1";
            yield return "CREATE PROCEDURE dbo.prdLiquidar @Empresa char(3), @Origen int, @Destino int, @Usuario varchar(30) = NULL AS RETURN 1";
            yield return "CREATE PROCEDURE dbo.prdLiquidarProv @Empresa char(3), @Origen int, @Destino int AS RETURN 1";
            yield return "CREATE PROCEDURE dbo.prdCopiarCliente @EmpresaOrigen char(3), @EmpresaDestino char(3), @NumCliente char(10) AS RETURN 0";
            yield return DeProduccion("trgPreContUpd_produccion.sql");
            yield return DeProduccion("prdContabilizar_produccion.sql");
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
            try
            {
                baseDatos = "NestoApiTest_Diario_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}] COLLATE Modern_Spanish_CI_AI");
                XDocument ssdl = EsquemaDesdeSsdl.Leer();
                foreach (string tabla in TABLAS)
                {
                    Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
                }
                foreach (string sql in Objetos())
                {
                    Ejecutar(baseDatos, sql);
                }
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se puede probar contra SQL de verdad: " + ex.Message;
                baseDatos = null;
                return;
            }
            var setup = new AppDomainSetup
            {
                ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
                ConfigurationFile = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile
            };
            dominio = AppDomain.CreateDomain("DiarioContableLocalDb", null, setup);
            ejecutor = (EjecutorDiarioContableLocalDb)dominio.CreateInstanceAndUnwrap(
                typeof(EjecutorDiarioContableLocalDb).Assembly.FullName, typeof(EjecutorDiarioContableLocalDb).FullName);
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
        public void Lineas_GuardarModificarYBorrar_ConElDisparadorDeVerdad() => Escenario(nameof(Lineas_GuardarModificarYBorrar_ConElDisparadorDeVerdad));

        [TestMethod]
        public void ModificarLaQueHaCambiadoOtro_409YNoLaPisa() => Escenario(nameof(ModificarLaQueHaCambiadoOtro_409YNoLaPisa));

        [TestMethod]
        public void Contabilizar_AsientoManual_YVaciaElDiario() => Escenario(nameof(Contabilizar_AsientoManual_YVaciaElDiario));

        [TestMethod]
        public void Contabilizar_Predefinido_SeQuedaSinFecha() => Escenario(nameof(Contabilizar_Predefinido_SeQuedaSinFecha));

        [TestMethod]
        public void Contabilizar_Caja_SoloLasLiquidadas() => Escenario(nameof(Contabilizar_Caja_SoloLasLiquidadas));

        [TestMethod]
        public void Contabilizar_ConUnaLineaQueNoEstabaEnPantalla_NoTocaNada() => Escenario(nameof(Contabilizar_ConUnaLineaQueNoEstabaEnPantalla_NoTocaNada));

        [TestMethod]
        public void Contabilizar_FallaElProcedimiento_NoQuedaNada() => Escenario(nameof(Contabilizar_FallaElProcedimiento_NoQuedaNada));

        [TestMethod]
        public void Contabilizar_ClienteYProveedorConContrapartida_ASusExtractos() => Escenario(nameof(Contabilizar_ClienteYProveedorConContrapartida_ASusExtractos));

        [TestMethod]
        public void Contabilizar_ContrapartidaEnBlancoDeNestoViejo_NoEstorba() => Escenario(nameof(Contabilizar_ContrapartidaEnBlancoDeNestoViejo_NoEstorba));

        [TestMethod]
        public void Ensayo_NoEscribe() => Escenario(nameof(Ensayo_NoEscribe));

        [TestMethod]
        public void LeerDiariosYCuentas() => Escenario(nameof(LeerDiariosYCuentas));
    }

    /// <summary>Lo que corre dentro del AppDomain aparte: el NVEntities de verdad contra la base de prueba.</summary>
    public sealed class EjecutorDiarioContableLocalDb : MarshalByRefObject
    {
        private sealed class ConfiguracionProveedor : DbConfiguration
        {
            public ConfiguracionProveedor(Assembly proveedor)
            {
                Type tipo = proveedor.GetType("System.Data.Entity.SqlServer.SqlProviderServices", true);
                SetProviderServices("System.Data.SqlClient", (System.Data.Entity.Core.Common.DbProviderServices)tipo.GetProperty("Instance").GetValue(null));
            }
        }

        private const string EMPRESA = "1";
        private string cadena;
        private MetadataWorkspace metadatos;
        private readonly List<Exception> registradas = new List<Exception>();

        public override object InitializeLifetimeService() => null;

        public void Preparar(string cadenaConexion, string rutaProveedor)
        {
            cadena = cadenaConexion;
            DbConfiguration.SetConfiguration(new ConfiguracionProveedor(Assembly.LoadFrom(rutaProveedor)));
            Database.SetInitializer<NVEntities>(null);
            metadatos = new MetadataWorkspace(
                new[] { "res://*/Models.NestoEntities.csdl", "res://*/Models.NestoEntities.ssdl", "res://*/Models.NestoEntities.msl" },
                new[] { typeof(NVEntities).Assembly });
            UnidadDeTrabajo.Registrador = e => registradas.Add(e);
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
            registradas.Clear();
            try
            {
                foreach (string tabla in DiarioContableLocalDbTests.TABLAS.Concat(DiarioContableLocalDbTests.OTRAS))
                {
                    Sql($"DELETE FROM dbo.[{tabla}]");
                }
                Datos();
                MethodInfo metodo = GetType().GetMethod(nombre, BindingFlags.NonPublic | BindingFlags.Instance);
                object r = metodo.Invoke(this, null);
                if (r is Task t)
                {
                    t.GetAwaiter().GetResult();
                }
                return string.Empty;
            }
            catch (TargetInvocationException ex)
            {
                return ex.InnerException?.GetType().Name + ": " + ex.InnerException?.Message;
            }
            catch (Exception ex)
            {
                return ex.GetType().Name + ": " + ex.Message;
            }
        }

        // ---- utilidades (por OTRA conexión: lo confirmado) ----

        private void Sql(string sql, params object[] valores)
        {
            using (var conexion = new SqlConnection(cadena))
            using (var comando = new SqlCommand(sql, conexion))
            {
                for (int i = 0; i < valores.Length; i++)
                {
                    _ = comando.Parameters.AddWithValue("@p" + i.ToString(CultureInfo.InvariantCulture), valores[i] ?? DBNull.Value);
                }
                conexion.Open();
                _ = comando.ExecuteNonQuery();
            }
        }

        private object Valor(string sql, params object[] valores)
        {
            using (var conexion = new SqlConnection(cadena))
            using (var comando = new SqlCommand(sql, conexion))
            {
                for (int i = 0; i < valores.Length; i++)
                {
                    _ = comando.Parameters.AddWithValue("@p" + i.ToString(CultureInfo.InvariantCulture), valores[i] ?? DBNull.Value);
                }
                conexion.Open();
                object v = comando.ExecuteScalar();
                return v is DBNull ? null : v;
            }
        }

        private int Contar(string sql, params object[] valores) => Convert.ToInt32(Valor(sql, valores), CultureInfo.InvariantCulture);

        private static readonly DateTime DIA = new DateTime(2026, 12, 29);

        private void Datos()
        {
            Sql("INSERT INTO dbo.Empresas ([Número], LongitudCuenta) VALUES ('1', 8)");
            Sql("INSERT INTO dbo.ContadoresEmpresa VALUES ('1', 1000)");
            // CamposNecesarios, vacía: esa comprobación usa «delegacion» sin tilde sobre una tabla temporal, y tempdb de LocalDB distingue tildes (la del
            // servidor no). La hace antes ContabilidadService
            Sql("INSERT INTO dbo.Diarios VALUES ('1', 'Carlos', 'Diario de Carlos', 0, 0, 0, 0), ('1', '_Fijo', 'Todos los meses', 0, 0, 1, 0), ('1', '_Caja', 'Caja', 0, 1, 0, 0), ('1', 'Viejo', 'Anulado', 0, 0, 0, -1)");
            Sql("INSERT INTO dbo.PlanCuentas (Empresa, [Nº Cuenta], Concepto, Estado) VALUES ('1', '57200013', 'CaixaBank', 0), ('1', '55500000', 'Pendiente', 0), ('1', '55500049', 'La vieja', -1)");
            Sql("INSERT INTO dbo.Clientes (Empresa, [Nº Cliente], Contacto, Nombre, Grupo, Estado, ClientePrincipal) VALUES ('1', '15191', '0', 'El Edén', 'CLI', 0, 1)");
            Sql("INSERT INTO dbo.Proveedores (Empresa, [Número], Contacto, Nombre, Grupo, Estado, ProveedorPrincipal) VALUES ('1', '433', '0', 'Lisap', 'ACR', 0, 1)");
            Sql("INSERT INTO dbo.GruposCliente VALUES ('1', 'CLI', '43000000', '43100000', '43150000')");
            Sql("INSERT INTO dbo.GruposProveedor VALUES ('1', 'ACR', '41000000', '41100000')");
            Sql("INSERT INTO dbo.FormasPago (Empresa, [Número], [Descripción]) VALUES ('1', 'TRN', 'Transferencia')");
            Sql("INSERT INTO dbo.[ParámetrosIVA] (Empresa, [IVA Cliente/Prov], [IVA Producto], [% IVA]) VALUES ('1', 'G21', 'G21', 21)");
        }

        private ServicioDiarioContable Servicio() => new ServicioDiarioContable { CrearContexto = Contexto };

        private static LineaDiarioDTO Linea(string cuenta, decimal debe, decimal haber, int asiento = 1, string diario = "Carlos") => new LineaDiarioDTO
        {
            Empresa = EMPRESA, Diario = diario, TipoCuenta = "1", Cuenta = cuenta, Concepto = "Traspaso", Documento = "TRF", Debe = debe, Haber = haber, Fecha = DIA, Asiento = asiento
        };

        private async Task<PeticionContabilizarDiario> Peticion(string diario = "Carlos", bool ensayo = false) => new PeticionContabilizarDiario
        {
            Empresa = EMPRESA, Diario = diario, Ensayo = ensayo,
            Lineas = (await Servicio().LeerLineas(EMPRESA, diario)).Select(l => new LineaEnPantallaDiario { NumeroOrden = l.NumeroOrden, Version = l.Version }).ToList()
        };

        private static async Task<NestoBusinessException> Rechaza(Func<Task> accion)
        {
            try
            {
                await accion();
            }
            catch (NestoBusinessException ex)
            {
                return ex;
            }
            throw new AssertFailedException("Tenía que rechazarlo.");
        }

        private async Task Lineas_GuardarModificarYBorrar_ConElDisparadorDeVerdad()
        {
            LineaDiarioDTO nueva = Linea("55500000", 100, 0);
            nueva.IvaClienteProveedor = nueva.IvaProducto = "G21";
            nueva.Fecha = null;
            LineaDiarioDTO guardada = await Servicio().CrearLinea(nueva, "NUEVAVISION\\Carlos");
            Assert.IsTrue(guardada.NumeroOrden > 0);
            Assert.AreEqual(21M, guardada.ImporteIva);
            Assert.AreEqual(121M, guardada.ImporteApunte);
            Assert.AreEqual("Pendiente", guardada.NombreCuenta);
            Assert.IsNull(guardada.Fecha);
            Assert.AreEqual(1753, Contar("SELECT YEAR(Fecha) FROM dbo.PreContabilidad"));
            LineaDiarioDTO otra = await Servicio().CrearLinea(Linea("57200013", 7, 0), "Carlos");

            guardada.Debe = 0;
            guardada.Haber = 200;
            guardada.Contrapartida = "57200013";
            LineaDiarioDTO modificada = await Servicio().ModificarLinea(guardada.NumeroOrden, guardada, "Carlos");
            Assert.AreEqual(-242M, modificada.ImporteApunte);
            Assert.AreEqual("CaixaBank", modificada.NombreContrapartida);
            Assert.AreNotEqual(guardada.Version, modificada.Version);
            Assert.AreEqual(modificada.Version, (await Servicio().LeerLineas(EMPRESA, "Carlos")).Single(l => l.NumeroOrden == modificada.NumeroOrden).Version);
            Assert.AreEqual(7, Contar("SELECT ImporteApunte FROM dbo.PreContabilidad WHERE [Nº Orden] = @p0", otra.NumeroOrden));

            await Servicio().BorrarLinea(EMPRESA, guardada.NumeroOrden);
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.PreContabilidad"));
            Assert.AreEqual(HttpStatusCode.NotFound, (await Rechaza(() => Servicio().BorrarLinea(EMPRESA, guardada.NumeroOrden))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Rechaza(() => Servicio().CrearLinea(Linea("57200013", 1, 1), "Carlos"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await Rechaza(() => Servicio().CrearLinea(Linea("57200013", 1, 0, 1, "Viejo"), "Carlos"))).StatusCode);
        }

        private async Task ModificarLaQueHaCambiadoOtro_409YNoLaPisa()
        {
            LineaDiarioDTO mia = await Servicio().CrearLinea(Linea("57200013", 7, 0), "Carlos");
            Sql("UPDATE dbo.PreContabilidad SET Debe = 9, Usuario = 'Paloma' WHERE [Nº Orden] = @p0", mia.NumeroOrden);
            mia.Concepto = "Otro";
            NestoBusinessException ex = await Rechaza(() => Servicio().ModificarLinea(mia.NumeroOrden, mia, "Carlos"));
            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            StringAssert.Contains(ex.Message, "Paloma");
            Assert.AreEqual(9, Contar("SELECT Debe FROM dbo.PreContabilidad"));
        }

        private async Task Contabilizar_AsientoManual_YVaciaElDiario()
        {
            _ = await Servicio().CrearLinea(Linea("57200013", 100, 0), "Carlos");
            _ = await Servicio().CrearLinea(Linea("55500000", 0, 100), "Carlos");
            _ = await Servicio().CrearLinea(Linea("57200013", 5, 0, 2), "Carlos");
            _ = await Servicio().CrearLinea(Linea("55500000", 0, 5, 2), "Carlos");
            ResultadoContabilizarDiario r = await Servicio().Contabilizar(await Peticion(), "Carlos");
            Assert.IsTrue(r.Contabilizado, r.Mensaje);
            Assert.AreEqual(2, r.Asientos);
            Assert.AreEqual(Contar("SELECT MAX(Asiento) FROM dbo.Contabilidad"), r.UltimoAsiento);
            Assert.AreEqual(4, Contar("SELECT COUNT(*) FROM dbo.Contabilidad"));
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.PreContabilidad"));
        }

        private async Task Contabilizar_Predefinido_SeQuedaSinFecha()
        {
            _ = await Servicio().CrearLinea(Linea("57200013", 100, 0, 1, "_Fijo"), "Carlos");
            _ = await Servicio().CrearLinea(Linea("55500000", 0, 100, 1, "_Fijo"), "Carlos");
            ResultadoContabilizarDiario r = await Servicio().Contabilizar(await Peticion("_Fijo"), "Carlos");
            Assert.IsTrue(r.Contabilizado, r.Mensaje);
            List<LineaDiarioDTO> quedan = await Servicio().LeerLineas(EMPRESA, "_Fijo");
            Assert.AreEqual(2, quedan.Count);
            Assert.IsTrue(quedan.All(l => l.Fecha == null));
            // Y sin poner la fecha otra vez, no se contabiliza
            r = await Servicio().Contabilizar(await Peticion("_Fijo"), "Carlos");
            Assert.IsFalse(r.Contabilizado);
            StringAssert.Contains(r.Errores[0].Mensaje, "Falta la fecha");
            Assert.AreEqual(2, Contar("SELECT COUNT(*) FROM dbo.Contabilidad"));
        }

        private async Task Contabilizar_Caja_SoloLasLiquidadas()
        {
            LineaDiarioDTO debe = Linea("57200013", 100, 0, 1, "_Caja"), haber = Linea("55500000", 0, 100, 1, "_Caja");
            debe.CajaLiquidada = haber.CajaLiquidada = true;
            _ = await Servicio().CrearLinea(debe, "Carlos");
            _ = await Servicio().CrearLinea(haber, "Carlos");
            _ = await Servicio().CrearLinea(Linea("57200013", 3, 0, 2, "_Caja"), "Carlos");
            ResultadoContabilizarDiario r = await Servicio().Contabilizar(await Peticion("_Caja"), "Carlos");
            Assert.IsTrue(r.Contabilizado, r.Mensaje);
            Assert.AreEqual(2, Contar("SELECT COUNT(*) FROM dbo.Contabilidad"));
            Assert.AreEqual(3, Contar("SELECT Debe FROM dbo.PreContabilidad"));
        }

        private async Task Contabilizar_ConUnaLineaQueNoEstabaEnPantalla_NoTocaNada()
        {
            _ = await Servicio().CrearLinea(Linea("57200013", 100, 0), "Carlos");
            _ = await Servicio().CrearLinea(Linea("55500000", 0, 100), "Carlos");
            PeticionContabilizarDiario peticion = await Peticion();
            _ = await Servicio().CrearLinea(Linea("57200013", 1, 0, 2), "Paloma");
            ResultadoContabilizarDiario r = await Servicio().Contabilizar(peticion, "Carlos");
            Assert.IsFalse(r.Contabilizado);
            Assert.AreEqual(ReglasDiarioContable.CODIGO_CAMBIADO, r.Codigo);
            StringAssert.Contains(r.Mensaje, "de Paloma");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.Contabilidad"));
            Assert.AreEqual(3, Contar("SELECT COUNT(*) FROM dbo.PreContabilidad"));
        }

        private async Task Contabilizar_FallaElProcedimiento_NoQuedaNada()
        {
            _ = await Servicio().CrearLinea(Linea("57200013", 100, 0), "Carlos");
            _ = await Servicio().CrearLinea(Linea("55500000", 0, 100), "Carlos");
            Sql("INSERT INTO dbo.FallosProvocados VALUES ('55500000')");
            PeticionContabilizarDiario peticion = await Peticion();
            Exception fallo = null;
            try
            {
                _ = await Servicio().Contabilizar(peticion, "Carlos");
            }
            catch (Exception ex)
            {
                fallo = ex;
            }
            StringAssert.Contains(fallo?.ToString() ?? string.Empty, "55500000");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.Contabilidad"));
            Assert.AreEqual(2, Contar("SELECT COUNT(*) FROM dbo.PreContabilidad"));
            Assert.AreEqual(1000, Contar("SELECT UltAsientoContable FROM dbo.ContadoresEmpresa"));
        }

        private async Task Contabilizar_ClienteYProveedorConContrapartida_ASusExtractos()
        {
            LineaDiarioDTO cliente = Linea("15191", 0, 50);
            cliente.TipoCuenta = "2"; cliente.TipoApunte = "3"; cliente.Contacto = "0"; cliente.FormaPago = "TRN"; cliente.Contrapartida = "57200013";
            LineaDiarioDTO proveedor = Linea("433", 30, 0, 2);
            proveedor.TipoCuenta = "3"; proveedor.TipoApunte = "3"; proveedor.Contacto = "0"; proveedor.Delegacion = "ALG"; proveedor.FormaVenta = "VAR"; proveedor.Contrapartida = "57200013";
            _ = await Servicio().CrearLinea(cliente, "Carlos");
            _ = await Servicio().CrearLinea(proveedor, "Carlos");
            ResultadoContabilizarDiario r = await Servicio().Contabilizar(await Peticion(), "Carlos");
            Assert.IsTrue(r.Contabilizado, string.Join(" | ", r.Errores.Select(e => e.Mensaje)));
            Assert.AreEqual(4, Contar("SELECT COUNT(*) FROM dbo.Contabilidad"));
            Assert.AreEqual(0, Contar("SELECT SUM(Debe - Haber) FROM dbo.Contabilidad"));
            Assert.AreEqual(-50, Contar("SELECT Importe FROM dbo.ExtractoCliente"));
            Assert.AreEqual(-30, Contar("SELECT Importe FROM dbo.ExtractoProveedor"));
        }

        private async Task Contabilizar_ContrapartidaEnBlancoDeNestoViejo_NoEstorba()
        {
            _ = await Servicio().CrearLinea(Linea("57200013", 100, 0), "Carlos");
            _ = await Servicio().CrearLinea(Linea("55500000", 0, 100), "Carlos");
            Sql("UPDATE dbo.PreContabilidad SET Contrapartida = '' WHERE Debe = 100");
            ResultadoContabilizarDiario r = await Servicio().Contabilizar(await Peticion(), "Carlos");
            Assert.IsTrue(r.Contabilizado, r.Mensaje);
            Assert.AreEqual(2, Contar("SELECT COUNT(*) FROM dbo.Contabilidad"));
        }

        private async Task Ensayo_NoEscribe()
        {
            _ = await Servicio().CrearLinea(Linea("57200013", 100, 0), "Carlos");
            ResultadoContabilizarDiario mal = await Servicio().Contabilizar(await Peticion(ensayo: true), "Carlos");
            Assert.IsFalse(mal.Correcto);
            _ = await Servicio().CrearLinea(Linea("55500000", 0, 100), "Carlos");
            ResultadoContabilizarDiario bien = await Servicio().Contabilizar(await Peticion(ensayo: true), "Carlos");
            Assert.IsTrue(bien.Correcto && bien.Ensayo && !bien.Contabilizado);
            Assert.AreEqual(2, Contar("SELECT COUNT(*) FROM dbo.PreContabilidad"));
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.Contabilidad"));
        }

        private async Task LeerDiariosYCuentas()
        {
            List<DiarioContableDTO> diarios = await Servicio().LeerDiarios(EMPRESA);
            Assert.AreEqual("_Caja, _Fijo, Carlos", string.Join(", ", diarios.Select(d => d.Numero).OrderBy(n => n, StringComparer.Ordinal).OrderBy(n => n == "Carlos")));
            Assert.IsTrue(diarios.Single(d => d.Numero == "_Fijo").Predefinido);
            Assert.IsTrue(diarios.Single(d => d.Numero == "_Caja").Caja);
            List<CuentaDiarioDTO> cuentas = await Servicio().LeerCuentas(new PeticionCuentasDiario
            {
                Empresa = EMPRESA,
                Cuentas = new List<CuentaDiarioConsulta>
                {
                    new CuentaDiarioConsulta { TipoCuenta = "1", Cuenta = "55500049" }, new CuentaDiarioConsulta { TipoCuenta = "2", Cuenta = "15191" },
                    new CuentaDiarioConsulta { TipoCuenta = "3", Cuenta = "433" }, new CuentaDiarioConsulta { TipoCuenta = "2", Cuenta = "1" }
                }
            });
            Assert.IsTrue(cuentas[0].Anulada);
            Assert.AreEqual("El Edén", cuentas[1].Nombre);
            Assert.AreEqual("0", cuentas[2].Contacto);
            Assert.IsFalse(cuentas[3].Existe);
        }
    }
}
