using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Core.EntityClient;
using System.Data.Entity.Core.Metadata.Edm;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace NestoAPI.Tests.Infraestructure
{
    /// <summary>
    /// Sugerencia 1714 (17/12/26): «Desliquidar» contra un SQL Server de verdad (LocalDB; sin ella, Inconclusive), con el NVEntities de
    /// verdad, las tablas del SSDL y el procedimiento prdDesliquidar COPIADO TAL CUAL de producción (con su «rollback commit»). Lo que se
    /// prueba: el camino feliz (pendientes, filas, asiento borrado y rastro), que se llama por el extremo que no se equivoca, que un fallo a
    /// mitad (el rastro o el propio procedimiento) no deja NADA, y que la modificación del reembolso de un envío sigue igual por el núcleo.
    /// Como <see cref="CaminosTodoONadaLocalDbTests"/>: EF en un AppDomain aparte.
    /// </summary>
    [TestClass]
    public class DesliquidarLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";

        internal static readonly string[] TABLAS = { "ExtractoCliente", "LiquidacionesClientes", "Contabilidad", "Modificaciones" };

        private static string baseDatos;
        private static string motivoSinProbar;
        private static AppDomain dominio;
        private static EjecutorDesliquidarLocalDb ejecutor;

        /// <summary>prdDesliquidar de producción (17/12/26), sin tocar una coma.</summary>
        internal const string PRD_DESLIQUIDAR = @"CREATE PROCEDURE [dbo].[prdDesliquidar] @Empresa char(3),@NumOrden int  AS
declare @Asiento int -- número de asiento contable que hay que borrar
declare @NumOrdenDestino int -- [nº orden] del otro movimiento a desliquidar
declare @ImporteLiq money -- importe de la liquidación
declare @Signo bit -- indica si hay que cambiar el signo a los importes
declare @Exito bit -- indica si hay que hacer el rollback o el commit
declare @Remesa int -- para comprobar si el efecto ha sido remesado o no
set @Exito = 1 -- en principio no hay errores
set @signo=0 -- inicializo la variable
select @Asiento = asiento,@NumOrdenDestino=[nº orden liq],@Importeliq=importe from liquidacionesclientes where empresa=@empresa and [nº orden]=@numorden
if @NumOrdenDestino is null begin
	select @Asiento = asiento,@numordendestino = [nº orden],@importeliq=importe from liquidacionesclientes where empresa=@empresa and [nº orden liq]=@numorden
	set @signo=1 -- cambio luego los signos a los importes
	if @NumOrdenDestino is null begin
		raiserror('El movimiento no está liquidado',11,1)
		return(-1)
	end
end


if system_user!='NUEVAVISION\Carlos' begin
select @Remesa=remesa from extractocliente where empresa=@empresa and [nº orden]=@NumOrden
if @remesa is not null begin
	raiserror('No se pueden desliquidar efectos remesados',11,1)
	return(-2)
end
end


-- COMIENZO TRANSACCIÓN -------------------------------------------------------------
begin transaction
-- Modifico extracto cliente
if @Signo = 0 begin
	update extractocliente set importepdte=importepdte+@importeliq where empresa=@empresa and [nº orden]=@NumOrden
	update extractocliente set importepdte=importepdte-@importeliq where empresa=@empresa and [nº orden]=@NumOrdenDestino
end else begin
	update extractocliente set importepdte=importepdte-@importeliq where empresa=@empresa and [nº orden]=@NumOrden
	update extractocliente set importepdte=importepdte+@importeliq where empresa=@empresa and [nº orden]=@NumOrdenDestino
end
if @@error!=0 begin
	raiserror('No se pudo incrementar los importes',11,1)
	set @Exito = 0
	goto Fin
end
-- Borro liquidacionesclientes
delete liquidacionesclientes where empresa=@empresa and (([nº orden]=@numorden and [nº orden liq]=@numordendestino) or ([nº orden liq]=@numorden and [nº orden] = @numordendestino))
if @@error!=0 begin
	raiserror('No se pudieron borrar las liquidaciones',11,1)
	set @Exito = 0
	goto Fin
end
-- Borro Contabilidad
if @asiento is not null begin
	delete contabilidad where empresa=@empresa and asiento = @asiento
	if @@error!=0 begin
		raiserror('No se pudo borrar la contabilidad',11,1)
		set @Exito = 0
		goto Fin
	end
end
fin:
if @Exito=0 begin
	rollback commit
	return (-3)
end else begin
	commit transaction -- FIN DE LA TRANSACCIÓN -----------------------------------------------------------------
	return(1)
end";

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
                baseDatos = "NestoApiTest_Desliquidar_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
                XDocument ssdl = EsquemaDesdeSsdl.Leer();
                foreach (string tabla in TABLAS)
                {
                    Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
                }
                Ejecutar(baseDatos, "CREATE TABLE dbo.FallosProvocados (Que nvarchar(100) NOT NULL)");
                Ejecutar(baseDatos, @"CREATE TRIGGER dbo.trgPruebaModificaciones ON dbo.Modificaciones AFTER INSERT AS
IF EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = 'Modificaciones') RAISERROR('Fallo provocado al apuntar el rastro', 16, 1)");
                Ejecutar(baseDatos, @"CREATE TRIGGER dbo.trgPruebaExtracto ON dbo.ExtractoCliente AFTER UPDATE AS
IF EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = 'ExtractoCliente') RAISERROR('Fallo provocado al cambiar el pendiente', 16, 1)");
                Ejecutar(baseDatos, PRD_DESLIQUIDAR);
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
            dominio = AppDomain.CreateDomain("DesliquidarLocalDb", null, setup);
            ejecutor = (EjecutorDesliquidarLocalDb)dominio.CreateInstanceAndUnwrap(
                typeof(EjecutorDesliquidarLocalDb).Assembly.FullName, typeof(EjecutorDesliquidarLocalDb).FullName);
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
        public void Bien_DevuelveLosPendientesBorraLaParejaElAsientoYDejaRastro() => Escenario(nameof(Bien_DevuelveLosPendientesBorraLaParejaElAsientoYDejaRastro));

        [TestMethod]
        public void Ensayo_NoCambiaNada() => Escenario(nameof(Ensayo_NoCambiaNada));

        [TestMethod]
        public void FacturaConDosCobros_DeshaceSoloLaElegidaLlamandoPorElCobro() => Escenario(nameof(FacturaConDosCobros_DeshaceSoloLaElegidaLlamandoPorElCobro));

        [TestMethod]
        public void FallaElRastro_NoQuedaNadaDeshecho() => Escenario(nameof(FallaElRastro_NoQuedaNadaDeshecho));

        [TestMethod]
        public void FallaElProcedimientoConSuRollbackCommit_409LimpioYNoQuedaNada() => Escenario(nameof(FallaElProcedimientoConSuRollbackCommit_409LimpioYNoQuedaNada));

        [TestMethod]
        public void Remesado_409SinLlamarAlProcedimiento() => Escenario(nameof(Remesado_409SinLlamarAlProcedimiento));

        [TestMethod]
        public void ReembolsoDeEnvios_ElNucleoDesliquidaComoAntes() => Escenario(nameof(ReembolsoDeEnvios_ElNucleoDesliquidaComoAntes));
    }

    /// <summary>Lo que corre dentro del AppDomain aparte: el NVEntities de verdad contra la base de prueba.</summary>
    public sealed class EjecutorDesliquidarLocalDb : MarshalByRefObject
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
                foreach (string tabla in DesliquidarLocalDbTests.TABLAS.Concat(new[] { "FallosProvocados" }))
                {
                    Sql($"DELETE FROM dbo.[{tabla}]");
                }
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

        private void Movimiento(int numOrden, decimal importe, decimal pendiente, int? remesa = null) =>
            Sql("SET IDENTITY_INSERT dbo.ExtractoCliente ON; " +
                "INSERT INTO dbo.ExtractoCliente (Empresa, [Nº Orden], [Número], Contacto, Fecha, TipoApunte, [Nº Documento], Efecto, Concepto, Importe, ImportePdte, Remesa, FormaPago, Usuario) " +
                "VALUES (@p0, @p1, '31517', '0', '20261214', @p2, @p3, '1', @p4, @p5, @p6, @p7, 'TAR', 'prueba'); SET IDENTITY_INSERT dbo.ExtractoCliente OFF;",
                EMPRESA, numOrden, importe >= 0 ? "2" : "3", "NV" + numOrden, "Movimiento " + numOrden, importe, pendiente, remesa);

        private void Liquidacion(int a, int b, decimal importeDeA, int? asiento = null)
        {
            Sql("INSERT INTO dbo.LiquidacionesClientes (Empresa, [Nº Orden], [Nº Orden Liq], Fecha, Importe, Asiento) VALUES (@p0, @p1, @p2, GETDATE(), @p3, @p4)",
                EMPRESA, a, b, importeDeA, asiento);
            Sql("INSERT INTO dbo.LiquidacionesClientes (Empresa, [Nº Orden], [Nº Orden Liq], Fecha, Importe, Asiento) VALUES (@p0, @p1, @p2, GETDATE(), @p3, @p4)",
                EMPRESA, b, a, -importeDeA, asiento);
        }

        private void AsientoLiq(int asiento, decimal importe)
        {
            Sql("INSERT INTO dbo.Contabilidad (Empresa, Asiento, Diario, [Nº Cuenta], Concepto, Debe, Haber, Fecha) VALUES (@p0, @p1, '_LIQ', '43000000', 'Liquidación', 0, @p2, GETDATE())",
                EMPRESA, asiento, importe);
            Sql("INSERT INTO dbo.Contabilidad (Empresa, Asiento, Diario, [Nº Cuenta], Concepto, Debe, Haber, Fecha) VALUES (@p0, @p1, '_LIQ', '43100000', 'Liquidación', @p2, 0, GETDATE())",
                EMPRESA, asiento, importe);
        }

        private decimal Pendiente(int numOrden) => Convert.ToDecimal(Valor("SELECT ImportePdte FROM dbo.ExtractoCliente WHERE [Nº Orden] = @p0", numOrden), CultureInfo.InvariantCulture);

        private int Filas() => Contar("SELECT COUNT(*) FROM dbo.LiquidacionesClientes");

        private int Apuntes() => Contar("SELECT COUNT(*) FROM dbo.Contabilidad");

        private int Rastros() => Contar("SELECT COUNT(*) FROM dbo.Modificaciones WHERE Tabla = @p0", ReglaDesliquidar.TABLA_RASTRO);

        private static async Task<NestoBusinessException> Conflicto(Func<Task> accion)
        {
            try
            {
                await accion().ConfigureAwait(false);
            }
            catch (NestoBusinessException ex)
            {
                return ex;
            }
            throw new AssertFailedException("Se esperaba un 409");
        }

        private Task<ResultadoDesliquidarDTO> Desliquidar(NVEntities db, int movimiento, int? con = null, bool ensayo = false)
            => new ServicioDesliquidarEfectos(new RepositorioDesliquidarSql(db))
                .Desliquidar(new DesliquidarRequest { Empresa = EMPRESA, Movimiento = movimiento, Con = con, Ensayo = ensayo }, "NUEVAVISION\\Laura");

        // ---- escenarios ----

        private async Task Bien_DevuelveLosPendientesBorraLaParejaElAsientoYDejaRastro()
        {
            Movimiento(100, 100, 0);
            Movimiento(200, -100, 0);
            Liquidacion(100, 200, 100, asiento: 777);
            AsientoLiq(777, 100);

            using (NVEntities db = Contexto())
            {
                ResultadoDesliquidarDTO r = await Desliquidar(db, 100).ConfigureAwait(false);
                Assert.IsTrue(r.Hecho, r.Mensaje);
            }

            Assert.AreEqual(100M, Pendiente(100));
            Assert.AreEqual(-100M, Pendiente(200));
            Assert.AreEqual(0, Filas());
            Assert.AreEqual(0, Apuntes(), "El asiento de la liquidación se borra");
            Assert.AreEqual(1, Rastros());
            Assert.AreEqual("NUEVAVISION\\Laura", ((string)Valor("SELECT Usuario FROM dbo.Modificaciones")).Trim());
            Assert.AreEqual(0, registradas.Count, string.Join(" | ", registradas.Select(e => e.Message)));
        }

        private async Task Ensayo_NoCambiaNada()
        {
            Movimiento(100, 100, 0);
            Movimiento(200, -100, 0);
            Liquidacion(100, 200, 100, asiento: 777);
            AsientoLiq(777, 100);

            using (NVEntities db = Contexto())
            {
                ResultadoDesliquidarDTO r = await Desliquidar(db, 200, ensayo: true).ConfigureAwait(false);
                Assert.IsFalse(r.Hecho);
                Assert.AreEqual(1, r.Liquidaciones.Count);
                Assert.AreEqual(2, r.Liquidaciones[0].ApuntesAsiento);
                Assert.IsTrue(r.Liquidaciones[0].SePuede, r.Liquidaciones[0].Motivo);
            }

            Assert.AreEqual(0M, Pendiente(100));
            Assert.AreEqual(2, Filas());
            Assert.AreEqual(2, Apuntes());
            Assert.AreEqual(0, Rastros());
        }

        private async Task FacturaConDosCobros_DeshaceSoloLaElegidaLlamandoPorElCobro()
        {
            Movimiento(100, 150, 0);
            Movimiento(200, -100, 0);
            Movimiento(300, -50, 0);
            // Primero la del 300 y luego la del 200: si se llamara por el 100, el procedimiento cogería la que quisiera.
            Liquidacion(100, 300, 50);
            Liquidacion(100, 200, 100);

            using (NVEntities db = Contexto())
            {
                ResultadoDesliquidarDTO r = await Desliquidar(db, 100, con: 300).ConfigureAwait(false);
                Assert.IsTrue(r.Hecho, r.Mensaje);
            }

            Assert.AreEqual(50M, Pendiente(100));
            Assert.AreEqual(-50M, Pendiente(300));
            Assert.AreEqual(0M, Pendiente(200));
            Assert.AreEqual(2, Filas());
            Assert.AreEqual(2, Contar("SELECT COUNT(*) FROM dbo.LiquidacionesClientes WHERE [Nº Orden] = 200 OR [Nº Orden Liq] = 200"));
        }

        private async Task FallaElRastro_NoQuedaNadaDeshecho()
        {
            Movimiento(100, 100, 0);
            Movimiento(200, -100, 0);
            Liquidacion(100, 200, 100, asiento: 777);
            AsientoLiq(777, 100);
            Sql("INSERT INTO dbo.FallosProvocados (Que) VALUES ('Modificaciones')");

            using (NVEntities db = Contexto())
            {
                try
                {
                    _ = await Desliquidar(db, 100).ConfigureAwait(false);
                    throw new AssertFailedException("Tenía que fallar");
                }
                catch (NestoBusinessException ex)
                {
                    StringAssert.Contains(ex.Message, "Fallo provocado al apuntar el rastro");
                    StringAssert.EndsWith(ex.Message, "No se ha cambiado nada.");
                }
            }

            Assert.AreEqual(0M, Pendiente(100));
            Assert.AreEqual(0M, Pendiente(200));
            Assert.AreEqual(2, Filas());
            Assert.AreEqual(2, Apuntes());
            Assert.AreEqual(1, registradas.Count, "«[Todo o nada]» en ELMAH");
        }

        private async Task FallaElProcedimientoConSuRollbackCommit_409LimpioYNoQuedaNada()
        {
            Movimiento(100, 100, 0);
            Movimiento(200, -100, 0);
            Liquidacion(100, 200, 100, asiento: 777);
            AsientoLiq(777, 100);
            Sql("INSERT INTO dbo.FallosProvocados (Que) VALUES ('ExtractoCliente')");

            NestoBusinessException ex;
            using (NVEntities db = Contexto())
            {
                ex = await Conflicto(() => Desliquidar(db, 100)).ConfigureAwait(false);
            }

            Assert.AreEqual(System.Net.HttpStatusCode.Conflict, ex.StatusCode);
            StringAssert.StartsWith(ex.Message, "No se ha podido desliquidar: ");
            StringAssert.Contains(ex.Message, "No se pudo incrementar los importes");
            Assert.IsFalse(ex.Message.Contains("COMMIT"), "Sin el ruido del «rollback commit»: " + ex.Message);
            StringAssert.EndsWith(ex.Message, "No se ha cambiado nada.");
            Assert.AreEqual(0M, Pendiente(100));
            Assert.AreEqual(0M, Pendiente(200));
            Assert.AreEqual(2, Filas());
            Assert.AreEqual(2, Apuntes());
            Assert.AreEqual(0, Rastros());
        }

        private async Task Remesado_409SinLlamarAlProcedimiento()
        {
            Movimiento(100, 100, 0, remesa: 4567);
            Movimiento(200, -100, 0);
            Liquidacion(100, 200, 100);

            NestoBusinessException ex;
            using (NVEntities db = Contexto())
            {
                // Por el 200: el procedimiento solo miraría la remesa del 200 (que no tiene) y lo haría.
                ex = await Conflicto(() => Desliquidar(db, 200)).ConfigureAwait(false);
            }

            StringAssert.Contains(ex.Message, "El movimiento 100 está en la remesa 4567");
            Assert.AreEqual(2, Filas());
            Assert.AreEqual(0M, Pendiente(200));
        }

        private async Task ReembolsoDeEnvios_ElNucleoDesliquidaComoAntes()
        {
            Movimiento(100, 100, 0);
            Movimiento(200, -100, 0);
            Liquidacion(100, 200, 100);

            using (NVEntities db = Contexto())
            {
                ExtractoCliente enMemoria = await db.ExtractosCliente.SingleAsync(e => e.Nº_Orden == 100).ConfigureAwait(false);
                await new ProcedimientosExtractoCliente().DesliquidarAsync(db, EMPRESA, 100).ConfigureAwait(false);
                Assert.AreEqual(100M, enMemoria.ImportePdte, "Recarga lo que EF tenía en memoria, como antes");
            }

            Assert.AreEqual(100M, Pendiente(100));
            Assert.AreEqual(-100M, Pendiente(200));
            Assert.AreEqual(0, Filas());
        }
    }
}
