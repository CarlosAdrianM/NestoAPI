using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Tests.Infraestructure.Diagnostico;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Transactions;

namespace NestoAPI.Tests.Infraestructure
{
    /// <summary>
    /// Incidencia 1629, capa 2 (Carlos 10/12/26): el núcleo «todo o nada» contra un SQL Server DE VERDAD, con el mismo arnés que
    /// EscriturasAMediasLocalDbTests (LocalDB de Visual Studio; sin ella, Inconclusive): una base propia que se crea y se borra, y EF en un
    /// AppDomain APARTE (el proveedor de SQL Server se registra allí, sin tocar la configuración de EF del resto de los tests).
    /// </summary>
    [TestClass]
    public class UnidadDeTrabajoLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";

        private static string baseDatos;
        private static string motivoSinProbar;
        private static AppDomain dominio;
        private static EjecutorUnidadDeTrabajoLocalDb ejecutor;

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
                baseDatos = "NestoApiTest_TodoONada_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
                Ejecutar(baseDatos, "CREATE TABLE dbo.Filas (Id int IDENTITY(1,1) PRIMARY KEY, Texto nvarchar(50) NULL)");
                Ejecutar(baseDatos, "CREATE PROCEDURE dbo.prdHaceRollback AS IF @@TRANCOUNT > 0 ROLLBACK");
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se puede comprobar el núcleo contra SQL de verdad: " + ex.Message;
                baseDatos = null;
                return;
            }
            var setup = new AppDomainSetup
            {
                ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
                ConfigurationFile = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile
            };
            dominio = AppDomain.CreateDomain("UnidadDeTrabajoLocalDb", null, setup);
            ejecutor = (EjecutorUnidadDeTrabajoLocalDb)dominio.CreateInstanceAndUnwrap(
                typeof(EjecutorUnidadDeTrabajoLocalDb).Assembly.FullName, typeof(EjecutorUnidadDeTrabajoLocalDb).FullName);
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
        public void TodoBien_ConfirmaYDespuesLosEfectos() => Escenario(nameof(TodoBien_ConfirmaYDespuesLosEfectos));

        [TestMethod]
        public void UnErrorAMitad_DeshaceTodoRegistraYRelanzaLaOriginal() => Escenario(nameof(UnErrorAMitad_DeshaceTodoRegistraYRelanzaLaOriginal));

        [TestMethod]
        public void Postcondicion_SeEvaluaDentroYSiFallaDeshace() => Escenario(nameof(Postcondicion_SeEvaluaDentroYSiFallaDeshace));

        [TestMethod]
        public void ProcedimientoQueHaceRollback_NoSeConfirmaNada() => Escenario(nameof(ProcedimientoQueHaceRollback_NoSeConfirmaNada));

        [TestMethod]
        public void RollbackSinLanzarEnElLote_TransaccionPerdida() => Escenario(nameof(RollbackSinLanzarEnElLote_TransaccionPerdida));

        [TestMethod]
        public void LoPendienteSeDescarta_UnSaveChangesPosteriorNoLoGraba() => Escenario(nameof(LoPendienteSeDescarta_UnSaveChangesPosteriorNoLoGraba));

        [TestMethod]
        public void UnidaAUnaTransaccionDeFuera_NoConfirma_YSusEfectosEsperanAlCommitDeFuera() => Escenario(nameof(UnidaAUnaTransaccionDeFuera_NoConfirma_YSusEfectosEsperanAlCommitDeFuera));

        [TestMethod]
        public void UnidaAUnaTransaccionDeFueraQueSeDeshace_LosEfectosSeDescartan() => Escenario(nameof(UnidaAUnaTransaccionDeFueraQueSeDeshace_LosEfectosSeDescartan));

        [TestMethod]
        public void Anidadas_LaDeDentroSeUneYSusEfectosVanConLaDeFuera() => Escenario(nameof(Anidadas_LaDeDentroSeUneYSusEfectosVanConLaDeFuera));

        [TestMethod]
        public void Anidadas_SiFallaLaDeDentro_SeDeshaceTambienLaDeFuera() => Escenario(nameof(Anidadas_SiFallaLaDeDentro_SeDeshaceTambienLaDeFuera));

        [TestMethod]
        public void TransaccionAmbiente_SeUneYLosEfectosSoloConComplete() => Escenario(nameof(TransaccionAmbiente_SeUneYLosEfectosSoloConComplete));

        [TestMethod]
        public void Sincrona_ConfirmaYDeshace() => Escenario(nameof(Sincrona_ConfirmaYDeshace));
    }

    /// <summary>Lo que corre dentro del AppDomain aparte: EF con el proveedor de SQL Server y el núcleo.</summary>
    public sealed class EjecutorUnidadDeTrabajoLocalDb : MarshalByRefObject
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
        private readonly List<Exception> registradas = new List<Exception>();

        public override object InitializeLifetimeService() => null;

        public void Preparar(string cadenaConexion, string rutaProveedor)
        {
            cadena = cadenaConexion;
            DbConfiguration.SetConfiguration(new ConfiguracionProveedor(Assembly.LoadFrom(rutaProveedor)));
            Database.SetInitializer<DbContext>(null);
            var constructor = new DbModelBuilder();
            _ = constructor.Entity<FilaEscrituraAMedias>().ToTable("Filas");
            modelo = constructor.Build(new DbProviderInfo("System.Data.SqlClient", "2008")).Compile();
            UnidadDeTrabajo.Registrador = e => registradas.Add(e);
        }

        private DbContext Contexto() => new DbContext(new SqlConnection(cadena), modelo, true);

        /// <summary>Filas con ese texto, leídas por otra conexión (lo confirmado).</summary>
        private int Contar(string texto)
        {
            using (var conexion = new SqlConnection(cadena))
            using (var comando = new SqlCommand("SELECT COUNT(*) FROM dbo.Filas WHERE Texto = @t", conexion))
            {
                _ = comando.Parameters.AddWithValue("@t", texto);
                conexion.Open();
                return (int)comando.ExecuteScalar();
            }
        }

        private static void Anadir(DbContext db, string texto) => db.Set<FilaEscrituraAMedias>().Add(new FilaEscrituraAMedias { Texto = texto });

        /// <summary>"" si va bien; si no, el motivo.</summary>
        public string Escenario(string nombre)
        {
            registradas.Clear();
            try
            {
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

        private async Task TodoBien_ConfirmaYDespuesLosEfectos()
        {
            var orden = new List<string>();
            using (DbContext db = Contexto())
            {
                int r = await UnidadDeTrabajo.TodoONadaAsync(db, "Prueba bien", async u =>
                {
                    Assert.IsTrue(u.EsPropia);
                    Anadir(db, "bien");
                    Anadir(db, "bien");
                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                    _ = await db.Database.ExecuteSqlCommandAsync("UPDATE dbo.Filas SET Texto = 'bien' WHERE Texto = 'bien'").ConfigureAwait(false);
                    u.AlConfirmar(() => orden.Add($"efecto: {Contar("bien")} confirmadas, transacción {(db.Database.CurrentTransaction == null ? "cerrada" : "abierta")}"));
                    orden.Add("cuerpo");
                    return 7;
                }).ConfigureAwait(false);
                Assert.AreEqual(7, r);
                Assert.IsNull(db.Database.CurrentTransaction);
            }
            Assert.AreEqual(2, Contar("bien"));
            CollectionAssert.AreEqual(new[] { "cuerpo", "efecto: 2 confirmadas, transacción cerrada" }, orden);
            Assert.AreEqual(0, registradas.Count);
        }

        private async Task UnErrorAMitad_DeshaceTodoRegistraYRelanzaLaOriginal()
        {
            bool efecto = false;
            using (DbContext db = Contexto())
            {
                var original = new InvalidOperationException("Falló el segundo paso");
                InvalidOperationException lanzada = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => UnidadDeTrabajo.TodoONadaAsync(db, "Prueba error", async u =>
                {
                    Anadir(db, "error");
                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                    u.AlConfirmar(() => efecto = true);
                    throw original;
                })).ConfigureAwait(false);
                Assert.AreSame(original, lanzada, "Se relanza la excepción ORIGINAL");
                Assert.IsNull(db.Database.CurrentTransaction);
            }
            Assert.AreEqual(0, Contar("error"));
            Assert.IsFalse(efecto, "Sin confirmar, ningún efecto");
            Assert.AreEqual(1, registradas.Count);
            Assert.AreEqual("[Todo o nada] Prueba error deshecho: Falló el segundo paso", registradas[0].Message);
        }

        private async Task Postcondicion_SeEvaluaDentroYSiFallaDeshace()
        {
            int vistasDentro = -1;
            using (DbContext db = Contexto())
            {
                PostcondicionIncumplidaException ex = await Assert.ThrowsExceptionAsync<PostcondicionIncumplidaException>(() => UnidadDeTrabajo.TodoONadaAsync(db, "Prueba postcondición", async u =>
                {
                    Anadir(db, "post");
                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                }, async () =>
                {
                    vistasDentro = await db.Set<FilaEscrituraAMedias>().CountAsync(f => f.Texto == "post").ConfigureAwait(false);
                    return "Falta la baja de stock.";
                })).ConfigureAwait(false);
                Assert.AreEqual("Falta la baja de stock.", ex.Motivo);
            }
            Assert.AreEqual(1, vistasDentro, "La postcondición ve lo escrito: se evalúa DENTRO de la transacción");
            Assert.AreEqual(0, Contar("post"));
            StringAssert.StartsWith(registradas.Single().Message, "[Todo o nada] Prueba postcondición deshecho: Prueba postcondición: Falta la baja de stock.");

            using (DbContext db = Contexto())
            {
                await UnidadDeTrabajo.TodoONadaAsync(db, "Prueba postcondición buena", async u =>
                {
                    Anadir(db, "post2");
                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                }, () => Task.FromResult<string>(null)).ConfigureAwait(false);
            }
            Assert.AreEqual(1, Contar("post2"));
        }

        private async Task ProcedimientoQueHaceRollback_NoSeConfirmaNada()
        {
            using (DbContext db = Contexto())
            {
                Exception ex = null;
                try
                {
                    await UnidadDeTrabajo.TodoONadaAsync(db, "Prueba procedimiento", async u =>
                    {
                        Anadir(db, "proc");
                        _ = await db.SaveChangesAsync().ConfigureAwait(false);
                        _ = await db.Database.ExecuteSqlCommandAsync("EXEC dbo.prdHaceRollback").ConfigureAwait(false);
                    }).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    ex = e;
                }
                Assert.IsNotNull(ex, "Un procedimiento que deshace la transacción no puede acabar en «todo bien»");
            }
            Assert.AreEqual(0, Contar("proc"));
            Assert.AreEqual(1, registradas.Count);
        }

        private async Task RollbackSinLanzarEnElLote_TransaccionPerdida()
        {
            using (DbContext db = Contexto())
            {
                Exception ex = null;
                try
                {
                    await UnidadDeTrabajo.TodoONadaAsync(db, "Prueba lote", async u =>
                    {
                        Anadir(db, "lote");
                        _ = await db.SaveChangesAsync().ConfigureAwait(false);
                        _ = await db.Database.ExecuteSqlCommandAsync(TransactionalBehavior.DoNotEnsureTransaction, "IF @@TRANCOUNT > 0 ROLLBACK").ConfigureAwait(false);
                    }).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    ex = e;
                }
                Assert.IsNotNull(ex, "Sin la comprobación de @@TRANCOUNT, esto acabaría en «todo bien»");
                Assert.IsInstanceOfType(ex, typeof(TransaccionPerdidaException), ex.GetType().Name + ": " + ex.Message);
            }
            Assert.AreEqual(0, Contar("lote"));
        }

        private async Task LoPendienteSeDescarta_UnSaveChangesPosteriorNoLoGraba()
        {
            using (DbContext db = Contexto())
            {
                Anadir(db, "base");
                _ = db.SaveChanges();
                FilaEscrituraAMedias existente = db.Set<FilaEscrituraAMedias>().Single(f => f.Texto == "base");

                _ = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => UnidadDeTrabajo.TodoONadaAsync(db, "Prueba detach", u =>
                {
                    Anadir(db, "pendiente");
                    existente.Texto = "cambiada";
                    throw new InvalidOperationException("antes de guardar");
                })).ConfigureAwait(false);

                Assert.AreEqual(0, db.ChangeTracker.Entries().Count(e => e.State != EntityState.Unchanged && e.State != EntityState.Detached));
                Assert.AreEqual(0, db.SaveChanges(), "Un SaveChanges posterior no graba lo que se quedó a medias");
            }
            Assert.AreEqual(0, Contar("pendiente"));
            Assert.AreEqual(0, Contar("cambiada"));
            Assert.AreEqual(1, Contar("base"));
            StringAssert.Contains(registradas.Single().Message, "(2 cambios pendientes descartados del contexto)");
        }

        private async Task UnidaAUnaTransaccionDeFuera_NoConfirma_YSusEfectosEsperanAlCommitDeFuera()
        {
            bool efecto = false;
            using (DbContext db = Contexto())
            using (DbContextTransaction deFuera = db.Database.BeginTransaction())
            {
                await UnidadDeTrabajo.TodoONadaAsync(db, "Prueba unida", async u =>
                {
                    Assert.IsFalse(u.EsPropia);
                    Anadir(db, "unida");
                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                    u.AlConfirmar(() => efecto = true);
                }).ConfigureAwait(false);

                Assert.AreSame(deFuera, db.Database.CurrentTransaction, "La de fuera sigue abierta: la unidad no confirma");
                Assert.IsFalse(efecto, "Los efectos esperan al commit de la de fuera");
                Assert.AreEqual(0, ContarSinBloquear("unida"), "Nada confirmado todavía");
                deFuera.Commit();
                Assert.IsTrue(efecto, "Tras el commit de fuera, el efecto");
            }
            Assert.AreEqual(1, Contar("unida"));
        }

        private int ContarSinBloquear(string texto)
        {
            using (var conexion = new SqlConnection(cadena))
            using (var comando = new SqlCommand("SET LOCK_TIMEOUT 0; SELECT COUNT(*) FROM dbo.Filas WITH (READPAST) WHERE Texto = @t", conexion))
            {
                _ = comando.Parameters.AddWithValue("@t", texto);
                conexion.Open();
                return (int)comando.ExecuteScalar();
            }
        }

        private async Task UnidaAUnaTransaccionDeFueraQueSeDeshace_LosEfectosSeDescartan()
        {
            bool efecto = false;
            using (DbContext db = Contexto())
            {
                using (DbContextTransaction deFuera = db.Database.BeginTransaction())
                {
                    await UnidadDeTrabajo.TodoONadaAsync(db, "Prueba unida deshecha", async u =>
                    {
                        Anadir(db, "unida2");
                        _ = await db.SaveChangesAsync().ConfigureAwait(false);
                        u.AlConfirmar(() => efecto = true);
                    }).ConfigureAwait(false);
                    deFuera.Rollback();
                }
                // Otra transacción del mismo contexto que sí confirma no dispara efectos ajenos
                using (DbContextTransaction otra = db.Database.BeginTransaction())
                {
                    otra.Commit();
                }
            }
            Assert.IsFalse(efecto);
            Assert.AreEqual(0, Contar("unida2"));
        }

        private async Task Anidadas_LaDeDentroSeUneYSusEfectosVanConLaDeFuera()
        {
            var orden = new List<string>();
            using (DbContext db = Contexto())
            {
                await UnidadDeTrabajo.TodoONadaAsync(db, "Fuera", async fuera =>
                {
                    Anadir(db, "anidada");
                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                    await UnidadDeTrabajo.TodoONadaAsync(db, "Dentro", async dentro =>
                    {
                        Assert.IsFalse(dentro.EsPropia);
                        Anadir(db, "anidada");
                        _ = await db.SaveChangesAsync().ConfigureAwait(false);
                        dentro.AlConfirmar(() => orden.Add("dentro"));
                    }).ConfigureAwait(false);
                    orden.Add("cuerpo de fuera");
                    fuera.AlConfirmar(() => orden.Add("fuera"));
                }).ConfigureAwait(false);
            }
            Assert.AreEqual(2, Contar("anidada"));
            CollectionAssert.AreEqual(new[] { "cuerpo de fuera", "dentro", "fuera" }, orden);
        }

        private async Task Anidadas_SiFallaLaDeDentro_SeDeshaceTambienLaDeFuera()
        {
            bool efecto = false;
            using (DbContext db = Contexto())
            {
                _ = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => UnidadDeTrabajo.TodoONadaAsync(db, "Fuera", async fuera =>
                {
                    Anadir(db, "anidada2");
                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                    fuera.AlConfirmar(() => efecto = true);
                    await UnidadDeTrabajo.TodoONadaAsync(db, "Dentro", dentro => throw new InvalidOperationException("dentro")).ConfigureAwait(false);
                })).ConfigureAwait(false);
            }
            Assert.AreEqual(0, Contar("anidada2"));
            Assert.IsFalse(efecto);
            Assert.AreEqual("[Todo o nada] Fuera deshecho: dentro", registradas.Single().Message, "Se registra UNA vez, la de fuera");
        }

        private void TransaccionAmbiente_SeUneYLosEfectosSoloConComplete()
        {
            bool sinComplete = false;
            using (new TransactionScope())
            using (DbContext db = Contexto())
            {
                UnidadDeTrabajo.TodoONada(db, "Ambiente sin Complete", u =>
                {
                    Assert.IsFalse(u.EsPropia);
                    Anadir(db, "ambiente");
                    _ = db.SaveChanges();
                    u.AlConfirmar(() => sinComplete = true);
                });
            }
            Assert.IsFalse(sinComplete);
            Assert.AreEqual(0, Contar("ambiente"));

            bool conComplete = false;
            using (var scope = new TransactionScope())
            {
                using (DbContext db = Contexto())
                {
                    UnidadDeTrabajo.TodoONada(db, "Ambiente con Complete", u =>
                    {
                        Anadir(db, "ambiente");
                        _ = db.SaveChanges();
                        u.AlConfirmar(() => conComplete = true);
                    });
                }
                Assert.IsFalse(conComplete);
                scope.Complete();
            }
            Assert.IsTrue(conComplete);
            Assert.AreEqual(1, Contar("ambiente"));
        }

        private void Sincrona_ConfirmaYDeshace()
        {
            bool efecto = false;
            using (DbContext db = Contexto())
            {
                string r = UnidadDeTrabajo.TodoONada(db, "Síncrona", u =>
                {
                    Anadir(db, "sincrona");
                    _ = db.SaveChanges();
                    u.AlConfirmar(() => efecto = true);
                    return "hecho";
                }, () => null);
                Assert.AreEqual("hecho", r);
            }
            Assert.IsTrue(efecto);
            Assert.AreEqual(1, Contar("sincrona"));

            using (DbContext db = Contexto())
            {
                _ = Assert.ThrowsException<PostcondicionIncumplidaException>(() => UnidadDeTrabajo.TodoONada(db, "Síncrona mal", u =>
                {
                    Anadir(db, "sincrona2");
                    _ = db.SaveChanges();
                }, () => "No cuadra."));
            }
            Assert.AreEqual(0, Contar("sincrona2"));
        }
    }
}
