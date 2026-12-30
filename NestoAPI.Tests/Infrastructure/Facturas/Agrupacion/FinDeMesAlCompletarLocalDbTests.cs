using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Models;
using NestoAPI.Tests.Infraestructure;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Core.EntityClient;
using System.Data.Entity.Core.Metadata.Edm;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace NestoAPI.Tests.Infrastructure.Facturas.Agrupacion
{
    /// <summary>
    /// Novedad 1811: el script (sin USE ni GRANT), el repositorio de validaciones y la lectura del aviso contra un SQL Server de verdad (LocalDB;
    /// sin ella, Inconclusive), con las tablas del SSDL y el NVEntities de verdad en un AppDomain aparte.
    /// </summary>
    [TestClass]
    public class FinDeMesAlCompletarLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";

        [TestMethod]
        public void Script_Repositorio_YLecturaDelAviso()
        {
            string proveedor = new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "EntityFramework.SqlServer.dll"),
                Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "NestoAPI", "bin", "EntityFramework.SqlServer.dll"))
            }.FirstOrDefault(File.Exists);
            if (proveedor == null)
            {
                Assert.Inconclusive("No se encuentra EntityFramework.SqlServer.dll (hay que compilar NestoAPI antes).");
            }
            string baseDatos = "NestoApiTest_AlCompletar_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
            }
            catch (SqlException ex)
            {
                Assert.Inconclusive("Sin LocalDB no se puede probar contra SQL de verdad: " + ex.Message);
            }
            AppDomain dominio = null;
            try
            {
                XDocument ssdl = EsquemaDesdeSsdl.Leer();
                foreach (string tabla in new[] { "CabPedidoVta", "LinPedidoVta", "Modificaciones" })
                {
                    Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
                }
                Ejecutar(baseDatos, "CREATE TABLE dbo.ParametrosUsuario (Empresa char(3), Clave varchar(100), Usuario char(30), Valor varchar(255), Usuario2 varchar(50), [Fecha Modificación] datetime)");
                string script = File.ReadAllText(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "Scripts", "Novedad1811_FinDeMesAlCompletarValidaciones.sql")));
                for (int vez = 0; vez < 2; vez++) // idempotente
                {
                    foreach (string lote in Regex.Split(script, @"^GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)
                        .Select(l => Regex.Replace(l, @"^USE NV;\s*$", string.Empty, RegexOptions.Multiline))
                        .Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith("GRANT", StringComparison.OrdinalIgnoreCase)))
                    {
                        Ejecutar(baseDatos, lote);
                    }
                }
                Assert.AreEqual(1, Ejecutar(baseDatos, "SELECT COUNT(*) FROM dbo.ParametrosUsuario WHERE Valor = 'Apagado'"));

                dominio = AppDomain.CreateDomain("FinDeMesAlCompletarLocalDb", null, new AppDomainSetup
                {
                    ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
                    ConfigurationFile = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile
                });
                var ejecutor = (EjecutorFinDeMesAlCompletarLocalDb)dominio.CreateInstanceAndUnwrap(
                    typeof(EjecutorFinDeMesAlCompletarLocalDb).Assembly.FullName, typeof(EjecutorFinDeMesAlCompletarLocalDb).FullName);
                string fallo = ejecutor.Probar(SERVIDOR + ";Initial Catalog=" + baseDatos, proveedor);
                Assert.AreEqual(string.Empty, fallo);
            }
            finally
            {
                if (dominio != null)
                {
                    AppDomain.Unload(dominio);
                }
                SqlConnection.ClearAllPools();
                Ejecutar("master", $"ALTER DATABASE [{baseDatos}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{baseDatos}]");
            }
        }

        private static object Ejecutar(string catalogo, string sql)
        {
            using (var conexion = new SqlConnection(SERVIDOR + ";Initial Catalog=" + catalogo))
            using (var comando = new SqlCommand(sql, conexion))
            {
                conexion.Open();
                return comando.ExecuteScalar();
            }
        }
    }

    public sealed class EjecutorFinDeMesAlCompletarLocalDb : MarshalByRefObject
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

        public string Probar(string cadenaConexion, string rutaProveedor)
        {
            try
            {
                cadena = cadenaConexion;
                DbConfiguration.SetConfiguration(new ConfiguracionProveedor(Assembly.LoadFrom(rutaProveedor)));
                Database.SetInitializer<NVEntities>(null);
                metadatos = new MetadataWorkspace(
                    new[] { "res://*/Models.NestoEntities.csdl", "res://*/Models.NestoEntities.ssdl", "res://*/Models.NestoEntities.msl" },
                    new[] { typeof(NVEntities).Assembly });
                UnidadDeTrabajo.Registrador = e => { };
                Repositorio();
                Lectura();
                return string.Empty;
            }
            catch (Exception ex)
            {
                return ex.ToString();
            }
        }

        private void Repositorio()
        {
            var repositorio = new RepositorioAlCompletarFinDeMesSql(Contexto);
            var enero = new DateTime(2027, 1, 1);
            Assert.IsTrue(repositorio.TablaExiste());
            repositorio.Guardar("1", 10, enero, "Laura").GetAwaiter().GetResult();
            repositorio.Guardar("1", 10, enero, "Otra").GetAwaiter().GetResult();
            Assert.AreEqual("Laura", repositorio.Leer("1", enero).Single().Usuario, "queda quien lo validó primero");
            Assert.AreEqual(0, repositorio.Leer("1", enero.AddMonths(1)).Count, "vale solo para ese cierre");
            Assert.AreEqual(0, repositorio.Leer("3", enero).Count);
            Assert.IsTrue(repositorio.Quitar("1", 10, enero, "Otra").GetAwaiter().GetResult());
            Assert.IsFalse(repositorio.Quitar("1", 10, enero, "Otra").GetAwaiter().GetResult());
            using (NVEntities db = Contexto())
            {
                List<Modificacion> rastro = db.Modificaciones.ToList();
                Assert.AreEqual(2, rastro.Count, "poner y quitar; repetir no deja rastro");
                Assert.IsTrue(rastro.All(m => m.Tabla.Trim() == ServicioFacturarFinDeMes.TABLA_MODIFICACIONES));
            }
        }

        private void Lectura()
        {
            Pedido(20, true, "FDM", "2026-12-05", true);
            Pedido(21, true, "FDM", "2026-12-05", false);  // ya completado
            Pedido(22, false, "FDM", "2026-12-05", true);  // por entregas
            Pedido(23, true, "NRM", "2026-12-05", true);   // no es de fin de mes
            Pedido(24, true, "FDM", "2027-02-01", true);   // servido después del cierre
            using (NVEntities db = Contexto())
            {
                PedidoSinCompletarFinDeMes p = ServicioAlCompletarFinDeMes.LeerSinCompletar(db, "1", new DateTime(2027, 1, 1)).Single();
                Assert.AreEqual(20, p.Pedido);
                Assert.AreEqual(2, p.MesesSinCompletar);
                Assert.AreEqual(121m, p.TotalServido);
                Assert.AreEqual(1, p.LineasPendientes);
            }
        }

        private void Pedido(int numero, bool mantenerJunto, string periodo, string albaran, bool conPendiente)
        {
            Sql($"INSERT INTO dbo.CabPedidoVta (Empresa, [Número], [Nº Cliente], Contacto, [Periodo Facturacion], MantenerJunto, Agrupada, Usuario) VALUES ('1', {numero}, '2341', '0', '{periodo}', {(mantenerJunto ? 1 : 0)}, 0, 'prueba')");
            Sql($"INSERT INTO dbo.LinPedidoVta (Empresa, [Número], Estado, [Fecha Albarán], [Base Imponible], Total, Usuario) VALUES ('1', {numero}, 2, '{albaran.Replace("-", "")}', 100, 121, 'prueba')");
            if (conPendiente)
            {
                Sql($"INSERT INTO dbo.LinPedidoVta (Empresa, [Número], Estado, [Base Imponible], Total, Usuario) VALUES ('1', {numero}, -1, 9, 9, 'prueba')");
            }
        }

        private NVEntities Contexto()
        {
            var db = new NVEntities(new EntityConnection(metadatos, new SqlConnection(cadena), true), true);
            db.Configuration.LazyLoadingEnabled = false;
            db.Configuration.ProxyCreationEnabled = false;
            return db;
        }

        private void Sql(string sql)
        {
            using (var conexion = new SqlConnection(cadena))
            using (var comando = new SqlCommand(sql, conexion))
            {
                conexion.Open();
                _ = comando.ExecuteNonQuery();
            }
        }
    }
}
