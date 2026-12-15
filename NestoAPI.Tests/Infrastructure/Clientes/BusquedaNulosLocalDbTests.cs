using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Vendedores;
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
using System.Threading.Tasks;
using System.Xml.Linq;

namespace NestoAPI.Tests.Infrastructure.Clientes
{
    /// <summary>
    /// Sugerencia 1691 (15/12/26): GET api/Clientes?empresa=&amp;vendedor=&amp;filtro=&amp;incluirNulos=true contra un SQL Server DE VERDAD
    /// (LocalDB; sin ella, Inconclusive) con el NVEntities de verdad: que la consulta de los anulados se traduce a SQL (el filtro, el vendedor por
    /// la cabecera o por el grupo de producto, el orden y el tope) y que sin el parámetro sale lo de siempre. Las tablas salen del SSDL del EDMX
    /// (<see cref="EsquemaDesdeSsdl"/>); EF corre en un AppDomain aparte, como en <see cref="CaminosTodoONadaLocalDbTests"/>.
    /// </summary>
    [TestClass]
    public class BusquedaNulosLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";
        private static readonly string[] TABLAS = { "Clientes", "VendedoresClienteGrupoProducto", "CabFacturaVta" };

        private static string baseDatos;
        private static string motivoSinProbar;
        private static AppDomain dominio;
        private static EjecutorBusquedaNulosLocalDb ejecutor;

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
                baseDatos = "NestoApiTest_Nulos_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
                XDocument ssdl = EsquemaDesdeSsdl.Leer();
                foreach (string tabla in TABLAS)
                {
                    Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
                }
                Ejecutar(baseDatos, @"
INSERT dbo.Clientes (Empresa, [Nº Cliente], Contacto, Nombre, Vendedor, Estado, Usuario) VALUES
 ('1', '27120', '0', 'PELUQUERIA ANA', 'JE', 0, 'x'),
 ('1', '27121', '0', 'PELUQUERIA ANA BIS', 'OT', 0, 'x'),
 ('1', '17377', '1', 'PELUQUERIA ANA VIEJA', 'NV', -1, 'x'),
 ('1', '17000', '0', 'PELUQUERIA ANA CERRADA', 'JE', -1, 'x'),
 ('1', '16000', '0', 'PELUQUERIA ANA DE PELUQUERIA', 'NV', -1, 'x'),
 ('1', '15000', '0', 'OTRA COSA', 'NV', -1, 'x'),
 ('3', '14000', '0', 'PELUQUERIA ANA EMPRESA 3', 'NV', -1, 'x');
INSERT dbo.VendedoresClienteGrupoProducto (Empresa, Cliente, Contacto, GrupoProducto, Vendedor, Usuario) VALUES ('1', '16000', '0', 'PEL', 'JE', 'x');");
                Ejecutar(baseDatos, "INSERT dbo.Clientes (Empresa, [Nº Cliente], Contacto, Nombre, Vendedor, Estado, Usuario) " +
                    "SELECT '1', CAST(60000 + n AS varchar(10)), '0', 'SALON REPETIDO', 'NV', -1, 'x' " +
                    "FROM (SELECT TOP 60 ROW_NUMBER() OVER (ORDER BY object_id) AS n FROM sys.all_objects) AS q");
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se puede probar la búsqueda contra SQL de verdad: " + ex.Message;
                baseDatos = null;
                return;
            }
            var setup = new AppDomainSetup
            {
                ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
                ConfigurationFile = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile
            };
            dominio = AppDomain.CreateDomain("BusquedaNulosLocalDb", null, setup);
            ejecutor = (EjecutorBusquedaNulosLocalDb)dominio.CreateInstanceAndUnwrap(
                typeof(EjecutorBusquedaNulosLocalDb).Assembly.FullName, typeof(EjecutorBusquedaNulosLocalDb).FullName);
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
        public void SinIncluirNulos_LoDeSiempre()
        {
            ExigirLocalDb();

            Assert.AreEqual("27120/0 27121/0", ejecutor.Buscar(null, "PELUQUERIA ANA", false));
        }

        [TestMethod]
        public void ConIncluirNulos_ActivosPrimeroYLosNulosDeLaEmpresaDespues()
        {
            ExigirLocalDb();

            Assert.AreEqual("27120/0 27121/0 16000/0(-1) 17000/0(-1) 17377/1(-1)", ejecutor.Buscar(null, "PELUQUERIA ANA", true),
                "los nulos ordenados por número, sin los de otra empresa ni los que no coinciden");
        }

        [TestMethod]
        public void ConIncluirNulos_ElNumeroExactoPrimero()
        {
            ExigirLocalDb();

            Assert.AreEqual("17377/1(-1)", ejecutor.Buscar(null, "17377", true), "el anulado del caso de Manuel se encuentra por su número");
        }

        [TestMethod]
        public void ConIncluirNulosYVendedor_PorLaCabeceraOPorElGrupoDeProducto()
        {
            ExigirLocalDb();

            Assert.AreEqual("27120/0 16000/0(-1) 17000/0(-1)", ejecutor.Buscar("JE", "PELUQUERIA ANA", true),
                "17000 por la cabecera, 16000 por peluquería; 17377 está en NV y no sale con JE");
        }

        [TestMethod]
        public void ConIncluirNulos_ElTope()
        {
            ExigirLocalDb();

            string resultado = ejecutor.Buscar(null, "SALON REPETIDO", true);

            Assert.AreEqual(ClientesController.MAXIMO_NULOS_BUSQUEDA, resultado.Split(' ').Length);
            StringAssert.StartsWith(resultado, "60001/0(-1)", "ordenados por número");
        }
    }

    /// <summary>Lo que corre dentro del AppDomain aparte: el controlador con el NVEntities de verdad contra la base de prueba.</summary>
    public sealed class EjecutorBusquedaNulosLocalDb : MarshalByRefObject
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

        /// <summary>«cliente/contacto» separados por espacios, con «(-1)» los anulados.</summary>
        public string Buscar(string vendedor, string filtro, bool incluirNulos)
        {
            using (var db = new NVEntities(new EntityConnection(metadatos, new SqlConnection(cadena), true), true))
            {
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                var servicioVendedores = A.Fake<IServicioVendedores>();
                A.CallTo(() => servicioVendedores.VendedoresEquipo(A<string>._, A<string>._))
                    .ReturnsLazily((string e, string v) => Task.FromResult(new List<VendedorDTO> { new VendedorDTO { vendedor = v } }));
                var controller = new ClientesController(A.Fake<IGestorClientes>(), servicioVendedores, A.Fake<IGestorSincronizacion>(), dbInyectada: db);
                List<ClienteDTO> lista = controller.GetClientes("1", vendedor, filtro, incluirNulos: incluirNulos).Result.ToList();
                return string.Join(" ", lista.Select(c => $"{c.cliente}/{c.contacto}" + (c.estado < 0 ? $"({c.estado})" : string.Empty)));
            }
        }
    }
}
