using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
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
using System.Xml.Linq;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Sugerencia 1693 (15/12/26): los dos GET de pedidos pendientes de la plantilla contra un SQL Server DE VERDAD (LocalDB; sin ella,
    /// Inconclusive) con el NVEntities de verdad: que la consulta de los presupuestos vivos (TransicionPresupuesto.LineasPresupuestosVivos)
    /// y la marca EsPresupuesto de la lista de siempre se traducen a SQL, y que sin el parámetro salen los mismos pedidos que antes.
    /// Mismo andamiaje que <see cref="Clientes.BusquedaNulosLocalDbTests"/>.
    /// </summary>
    [TestClass]
    public class PresupuestosPlantillaLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";
        private static readonly string[] TABLAS = { "CabPedidoVta", "LinPedidoVta" };

        private static string baseDatos;
        private static string motivoSinProbar;
        private static AppDomain dominio;
        private static EjecutorPresupuestosPlantillaLocalDb ejecutor;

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
                baseDatos = "NestoApiTest_Presupuestos_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
                XDocument ssdl = EsquemaDesdeSsdl.Leer();
                foreach (string tabla in TABLAS)
                {
                    Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
                }
                // 930001 presupuesto (con un albarán viejo), 930002 pedido, 930003 presupuesto, 930004 presupuesto vivo con una línea en
                // picking (solo en la lista de pedidos, marcado), 930005 presupuesto todo en picking (no vivo), 930006 mezcla vieja (pedido),
                // 930007 presupuesto de otro cliente.
                Ejecutar(baseDatos, @"
INSERT dbo.CabPedidoVta (Empresa, [Número], [Nº Cliente], Fecha, NotaEntrega) VALUES
 ('1', 930001, '40535', '20261201', 0), ('1', 930002, '40535', '20261202', 0), ('1', 930003, '40535', '20261203', 0),
 ('1', 930004, '40535', '20261204', 0), ('1', 930005, '40535', '20261205', 0), ('1', 930006, '40535', '20261206', 0),
 ('1', 930007, '99999', '20261207', 0);
INSERT dbo.LinPedidoVta (Empresa, [Número], [Nº Cliente], Estado, Picking, [Base Imponible], [Fecha Entrega]) VALUES
 ('1', 930001, '40535', -3, NULL, 10, '20261220'), ('1', 930001, '40535', -3, 0, 5, '20261219'), ('1', 930001, '40535', 2, 3, 99, '20261101'),
 ('1', 930002, '40535', -1, NULL, 20, '20261220'),
 ('1', 930003, '40535', -3, NULL, 30, '20261220'),
 ('1', 930004, '40535', -3, NULL, 40, '20261220'), ('1', 930004, '40535', 1, 7, 1, '20261220'),
 ('1', 930005, '40535', -3, 7, 50, '20261220'),
 ('1', 930006, '40535', -3, NULL, 60, '20261220'), ('1', 930006, '40535', -1, NULL, 6, '20261220'),
 ('1', 930007, '99999', -3, NULL, 70, '20261220');");
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se puede probar la consulta contra SQL de verdad: " + ex.Message;
                baseDatos = null;
                return;
            }
            var setup = new AppDomainSetup
            {
                ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
                ConfigurationFile = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile
            };
            dominio = AppDomain.CreateDomain("PresupuestosPlantillaLocalDb", null, setup);
            ejecutor = (EjecutorPresupuestosPlantillaLocalDb)dominio.CreateInstanceAndUnwrap(
                typeof(EjecutorPresupuestosPlantillaLocalDb).Assembly.FullName, typeof(EjecutorPresupuestosPlantillaLocalDb).FullName);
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
            {
                conexion.Open();
                using (var comando = new SqlCommand(sql, conexion))
                {
                    _ = comando.ExecuteNonQuery();
                }
            }
        }

        private static void ExigirLocalDb()
        {
            if (ejecutor == null)
            {
                Assert.Inconclusive(motivoSinProbar ?? "Sin LocalDB.");
            }
        }

        [TestMethod]
        public void SinElParametro_LoDeSiempre()
        {
            ExigirLocalDb();

            Assert.AreEqual("930002 930004 930006", ejecutor.Numeros(false));
            Assert.AreEqual("930002:1:20.00:P0 930004:1:1.00:P1 930006:1:6.00:P0", ejecutor.Detalle(false),
                "por número, con las líneas de -1..1 y EsPresupuesto solo en el presupuesto vivo con picking");
        }

        [TestMethod]
        public void ConPresupuestos_SoloLosVivosDelMasRecienteAlMasAntiguo()
        {
            ExigirLocalDb();

            Assert.AreEqual("930003 930001", ejecutor.Numeros(true));
            Assert.AreEqual("930003:1:30.00:P1 930001:2:15.00:P1", ejecutor.Detalle(true),
                "sus líneas en presupuesto; sin el pedido, el que está en las dos, el que está todo en picking, la mezcla ni el de otro cliente");
        }
    }

    /// <summary>Lo que corre dentro del AppDomain aparte: el controlador con el NVEntities de verdad contra la base de prueba.</summary>
    public sealed class EjecutorPresupuestosPlantillaLocalDb : MarshalByRefObject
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
        }

        private NVEntities Contexto()
        {
            var db = new NVEntities(new EntityConnection(metadatos, new SqlConnection(cadena), true), true);
            db.Configuration.LazyLoadingEnabled = false;
            db.Configuration.ProxyCreationEnabled = false;
            return db;
        }

        public string Numeros(bool presupuestos)
        {
            using (NVEntities db = Contexto())
            {
                List<int> numeros = new PlantillaVentasController(A.Fake<IServicioPlantillaVenta>(), db).GetPedidosPendientes("1", "40535", presupuestos);
                // Sin el parámetro el orden no está garantizado (lo de siempre): se ordena aquí
                return string.Join(" ", presupuestos ? numeros : numeros.OrderBy(n => n).ToList());
            }
        }

        /// <summary>«número:líneas:base:P1/P0» separados por espacios, en el orden en que salen.</summary>
        public string Detalle(bool presupuestos)
        {
            using (NVEntities db = Contexto())
            {
                List<PedidoPendientePlantillaDTO> lista = new PlantillaVentasController(A.Fake<IServicioPlantillaVenta>(), db)
                    .GetPedidosPendientesDetalle("1", "40535", presupuestos);
                return string.Join(" ", lista.Select(p => $"{p.Numero}:{p.NumeroLineas}:{p.BaseImponible.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}:P{(p.EsPresupuesto ? 1 : 0)}"));
            }
        }
    }
}
