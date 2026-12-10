using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Diagnostico.EscriturasAMedias;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Data.Entity.Infrastructure.Interception;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Transactions;

namespace NestoAPI.Tests.Infraestructure.Diagnostico
{
    /// <summary>
    /// Incidencia 1629: el detector contra un SQL Server DE VERDAD (LocalDB de Visual Studio, como Issue687TransaccionAmbienteTests; sin ella,
    /// Inconclusive). Una base de datos propia que se crea y se borra. Comprueba lo que los fakes no pueden: que EF6 avisa del Committed de la
    /// transacción interna de SaveChanges y de ExecuteSqlCommand, que el rollback de BeginTransaction, el Dispose sin commit y el
    /// TransactionScope sin Complete descartan, y que un procedimiento que falla deja su mensaje real.
    ///
    /// EF se ejecuta en un AppDomain APARTE: el app.config de los tests no declara el proveedor de SQL Server y la configuración de EF es única
    /// por proceso (ver BaseDeDatosDeIntegracion); registrarlo aquí cambiaría el comportamiento de otros tests.
    /// </summary>
    [TestClass]
    public class EscriturasAMediasLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";

        private static string baseDatos;
        private static string motivoSinProbar;
        private static AppDomain dominio;
        private static EjecutorEscriturasAMediasLocalDb ejecutor;

        [ClassInitialize]
        public static void CrearBase(TestContext contextoPrueba)
        {
            string proveedor = RutaProveedorSqlServer();
            if (proveedor == null)
            {
                motivoSinProbar = "No se encuentra EntityFramework.SqlServer.dll (hay que compilar NestoAPI antes).";
                return;
            }
            try
            {
                baseDatos = "NestoApiTest_EscriturasAMedias_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
                Ejecutar(baseDatos, "CREATE TABLE dbo.Filas (Id int IDENTITY(1,1) PRIMARY KEY, Texto nvarchar(50) NULL)");
                Ejecutar(baseDatos, "CREATE PROCEDURE dbo.prdFallaStock AS RAISERROR('Se quedaría un stock negativo', 16, 1)");
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se puede comprobar el detector contra SQL de verdad: " + ex.Message;
                baseDatos = null;
                return;
            }
            var setup = new AppDomainSetup
            {
                ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
                ConfigurationFile = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile
            };
            dominio = AppDomain.CreateDomain("EscriturasAMediasLocalDb", null, setup);
            ejecutor = (EjecutorEscriturasAMediasLocalDb)dominio.CreateInstanceAndUnwrap(
                typeof(EjecutorEscriturasAMediasLocalDb).Assembly.FullName, typeof(EjecutorEscriturasAMediasLocalDb).FullName);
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

        private static string RutaProveedorSqlServer()
        {
            string carpeta = AppDomain.CurrentDomain.BaseDirectory;
            return new[]
            {
                Path.Combine(carpeta, "EntityFramework.SqlServer.dll"),
                Path.GetFullPath(Path.Combine(carpeta, "..", "..", "..", "NestoAPI", "bin", "EntityFramework.SqlServer.dll"))
            }.FirstOrDefault(File.Exists);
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
        public void SaveChanges_PasaPorCommittedYQuedaConfirmada() => Escenario(nameof(SaveChanges_PasaPorCommittedYQuedaConfirmada));

        [TestMethod]
        public void SaveChangesAsync_TambienSeConfirma() => Escenario(nameof(SaveChangesAsync_TambienSeConfirma));

        [TestMethod]
        public void BeginTransactionConRollback_Descarta() => Escenario(nameof(BeginTransactionConRollback_Descarta));

        [TestMethod]
        public void BeginTransactionSinCommitNiRollback_DisposedDescarta() => Escenario(nameof(BeginTransactionSinCommitNiRollback_DisposedDescarta));

        [TestMethod]
        public void BeginTransactionConCommit_Confirma() => Escenario(nameof(BeginTransactionConCommit_Confirma));

        [TestMethod]
        public void TransactionScope_SinComplete_DescartaYConComplete_Confirma() => Escenario(nameof(TransactionScope_SinComplete_DescartaYConComplete_Confirma));

        [TestMethod]
        public void ElCasoReal_GuardaYDespuesFallaElProcedimiento_SeRegistraConElErrorSql() => Escenario(nameof(ElCasoReal_GuardaYDespuesFallaElProcedimiento_SeRegistraConElErrorSql));

        [TestMethod]
        public void TodoEnUnaTransaccionQueSeDeshace_NoSeRegistra() => Escenario(nameof(TodoEnUnaTransaccionQueSeDeshace_NoSeRegistra));
    }

    public class FilaEscrituraAMedias
    {
        public int Id { get; set; }
        public string Texto { get; set; }
    }

    /// <summary>Lo que corre dentro del AppDomain aparte: EF con el proveedor de SQL Server, el interceptor registrado y el detector.</summary>
    public sealed class EjecutorEscriturasAMediasLocalDb : MarshalByRefObject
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
        private DbCompiledModel modelo;
        private readonly List<EntradaEscrituraAMedias> registradas = new List<EntradaEscrituraAMedias>();

        public override object InitializeLifetimeService() => null;

        public void Preparar(string cadenaConexion, string rutaProveedor)
        {
            cadena = cadenaConexion;
            DbConfiguration.SetConfiguration(new ConfiguracionProveedor(Assembly.LoadFrom(rutaProveedor)));
            Database.SetInitializer<DbContext>(null);
            var constructor = new DbModelBuilder();
            _ = constructor.Entity<FilaEscrituraAMedias>().ToTable("Filas");
            modelo = constructor.Build(new DbProviderInfo("System.Data.SqlClient", "2008")).Compile();
            DbInterception.Add(new InterceptorEscriturasAMedias());
            InterruptorEscrituraAMedias.Forzado = () => true;
            DetectorEscriturasAMedias.Registrador = e => registradas.Add(e);
        }

        private DbContext Contexto() => new DbContext(new SqlConnection(cadena), modelo, true);

        private static GrupoEscrituras Filas(ContextoEscrituras c, TipoEscritura tipo) =>
            c.Resumen().Grupos.SingleOrDefault(g => g.Objeto == "Filas" && g.Tipo == tipo) ?? new GrupoEscrituras();

        /// <summary>"" si va bien; si no, el motivo.</summary>
        public string Escenario(string nombre)
        {
            registradas.Clear();
            DetectorEscriturasAMedias.Soltar();
            try
            {
                MethodInfo metodo = GetType().GetMethod(nombre, BindingFlags.NonPublic | BindingFlags.Instance);
                _ = metodo.Invoke(this, null);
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
            finally
            {
                DetectorEscriturasAMedias.Soltar();
            }
        }

        private void SaveChanges_PasaPorCommittedYQuedaConfirmada()
        {
            ContextoEscrituras c = DetectorEscriturasAMedias.Abrir("POST api/prueba");
            using (DbContext db = Contexto())
            {
                _ = db.Set<FilaEscrituraAMedias>().Add(new FilaEscrituraAMedias { Texto = "a" });
                _ = db.Set<FilaEscrituraAMedias>().Add(new FilaEscrituraAMedias { Texto = "b" });
                _ = db.SaveChanges();
            }
            Assert.AreEqual(2, Filas(c, TipoEscritura.Insert).Confirmadas, "La transacción interna de SaveChanges tiene que llegar a Committed");
            Assert.AreEqual(0, c.Resumen().Pendientes);
        }

        private void SaveChangesAsync_TambienSeConfirma()
        {
            ContextoEscrituras c = DetectorEscriturasAMedias.Abrir("POST api/prueba");
            using (DbContext db = Contexto())
            {
                _ = db.Set<FilaEscrituraAMedias>().Add(new FilaEscrituraAMedias { Texto = "async" });
                // Como en la API: el resto, en otro hilo tras el await (el contexto llega por el AsyncLocal)
                _ = System.Threading.Tasks.Task.Run(async () => await db.SaveChangesAsync().ConfigureAwait(false)).GetAwaiter().GetResult();
            }
            Assert.AreEqual(1, Filas(c, TipoEscritura.Insert).Confirmadas);
            Assert.AreEqual(0, c.Resumen().Pendientes);
        }

        private void BeginTransactionConRollback_Descarta()
        {
            ContextoEscrituras c = DetectorEscriturasAMedias.Abrir("POST api/prueba");
            using (DbContext db = Contexto())
            using (DbContextTransaction tx = db.Database.BeginTransaction())
            {
                _ = db.Set<FilaEscrituraAMedias>().Add(new FilaEscrituraAMedias { Texto = "c" });
                _ = db.SaveChanges();
                Assert.AreEqual(1, c.Resumen().Pendientes, "Dentro de la transacción: pendiente");
                tx.Rollback();
            }
            Assert.AreEqual(0, Filas(c, TipoEscritura.Insert).Confirmadas);
            Assert.AreEqual(1, Filas(c, TipoEscritura.Insert).Descartadas);
        }

        private void BeginTransactionSinCommitNiRollback_DisposedDescarta()
        {
            ContextoEscrituras c = DetectorEscriturasAMedias.Abrir("POST api/prueba");
            using (DbContext db = Contexto())
            using (db.Database.BeginTransaction())
            {
                _ = db.Set<FilaEscrituraAMedias>().Add(new FilaEscrituraAMedias { Texto = "d" });
                _ = db.SaveChanges();
            }
            Assert.AreEqual(0, Filas(c, TipoEscritura.Insert).Confirmadas);
            Assert.AreEqual(0, c.Resumen().Pendientes);
        }

        private void BeginTransactionConCommit_Confirma()
        {
            ContextoEscrituras c = DetectorEscriturasAMedias.Abrir("POST api/prueba");
            using (DbContext db = Contexto())
            using (DbContextTransaction tx = db.Database.BeginTransaction())
            {
                _ = db.Set<FilaEscrituraAMedias>().Add(new FilaEscrituraAMedias { Texto = "e" });
                _ = db.SaveChanges();
                _ = db.Database.ExecuteSqlCommand("UPDATE dbo.Filas SET Texto = 'e2' WHERE Texto = 'e'");
                tx.Commit();
            }
            Assert.AreEqual(1, Filas(c, TipoEscritura.Insert).Confirmadas);
            Assert.AreEqual(1, Filas(c, TipoEscritura.Update).Confirmadas);
        }

        private void TransactionScope_SinComplete_DescartaYConComplete_Confirma()
        {
            ContextoEscrituras c = DetectorEscriturasAMedias.Abrir("POST api/prueba");
            using (new TransactionScope())
            using (DbContext db = Contexto())
            {
                _ = db.Set<FilaEscrituraAMedias>().Add(new FilaEscrituraAMedias { Texto = "f" });
                _ = db.SaveChanges();
            }
            Assert.AreEqual(0, Filas(c, TipoEscritura.Insert).Confirmadas, "Sin Complete");

            using (var scope = new TransactionScope())
            {
                using (DbContext db = Contexto())
                {
                    _ = db.Set<FilaEscrituraAMedias>().Add(new FilaEscrituraAMedias { Texto = "g" });
                    _ = db.SaveChanges();
                }
                Assert.AreEqual(0, Filas(c, TipoEscritura.Insert).Confirmadas, "Antes del Complete");
                scope.Complete();
            }
            Assert.AreEqual(1, Filas(c, TipoEscritura.Insert).Confirmadas, "Con Complete");
        }

        private void ElCasoReal_GuardaYDespuesFallaElProcedimiento_SeRegistraConElErrorSql()
        {
            ContextoEscrituras c = DetectorEscriturasAMedias.Abrir("POST api/PedidosVenta/1/2/EntregarAhora");
            using (DbContext db = Contexto())
            {
                _ = db.Set<FilaEscrituraAMedias>().Add(new FilaEscrituraAMedias { Texto = "nota" });
                _ = db.SaveChanges();
                bool fallo = false;
                try
                {
                    _ = db.Database.ExecuteSqlCommand("EXEC dbo.prdFallaStock");
                }
                catch (SqlException)
                {
                    fallo = true;
                }
                Assert.IsTrue(fallo, "El procedimiento tenía que fallar");
                // Lo que lee la petición después no cuenta
                _ = db.Set<FilaEscrituraAMedias>().Count();
            }
            EntradaEscrituraAMedias e = DetectorEscriturasAMedias.Cerrar(c, c.Origen, 400, "400", "prueba", "{\"Message\":\"No se ha cambiado nada\"}", null);

            Assert.IsNotNull(e);
            Assert.AreEqual(e, registradas.Single());
            Assert.AreEqual("[Escritura a medias] POST api/PedidosVenta/1/2/EntregarAhora → 400: Filas I×1, EXEC prdFallaStock ✗", e.Mensaje);
            StringAssert.Contains(e.Detalle, "Se quedaría un stock negativo");
        }

        private void TodoEnUnaTransaccionQueSeDeshace_NoSeRegistra()
        {
            ContextoEscrituras c = DetectorEscriturasAMedias.Abrir("POST api/prueba");
            using (DbContext db = Contexto())
            using (DbContextTransaction tx = db.Database.BeginTransaction())
            {
                _ = db.Set<FilaEscrituraAMedias>().Add(new FilaEscrituraAMedias { Texto = "h" });
                _ = db.SaveChanges();
                try
                {
                    _ = db.Database.ExecuteSqlCommand("EXEC dbo.prdFallaStock");
                }
                catch (SqlException)
                {
                    tx.Rollback();
                }
            }
            Assert.IsNull(DetectorEscriturasAMedias.Cerrar(c, c.Origen, 400, "400", null, null, null));
            Assert.AreEqual(0, registradas.Count);
        }
    }
}
