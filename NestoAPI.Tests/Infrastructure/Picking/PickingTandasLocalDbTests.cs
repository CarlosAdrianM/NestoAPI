using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Picking.Tandas;
using NestoAPI.Models;
using NestoAPI.Models.Picking;
using NestoAPI.Tests.Infraestructure;
using System;
using System.Data.Entity;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace NestoAPI.Tests.Infrastructure.Picking
{
    /// <summary>
    /// Picking por tandas (30/12/26) de punta a punta contra un SQL Server de verdad (LocalDB; sin ella, Inconclusive): el GestorPicking, el
    /// rellenador y el reparto de stock de producción, con la tabla que crea Scripts/PickingListaDia_Tandas.sql. Las tablas del EDMX salen del
    /// SSDL, sin disparadores. Todo es del cliente 15191 porque sus pedidos no generan el correo de márgenes.
    /// </summary>
    [TestClass]
    public class PickingTandasLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";
        private static string baseDatos;
        private static string motivoSinProbar;
        private static string configuracion;
        private static AppDomain dominio;
        private static EjecutorPickingTandasLocalDb ejecutor;

        private static string[] LotesDelScript()
        {
            string ruta = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "Scripts", "PickingListaDia_Tandas.sql"));
            string sql = File.ReadAllText(ruta).Replace("ParametrosUsuario", "[ParámetrosUsuario]").Replace("USE NV;", "");
            return Regex.Split(sql, @"^\s*GO\s*$", RegexOptions.Multiline).Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith("GRANT")).ToArray();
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
            string nueva = "NestoApiTest_Tandas_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                Ejecutar("master", $"CREATE DATABASE [{nueva}] COLLATE Modern_Spanish_CI_AS");
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se puede probar contra SQL de verdad: " + ex.Message;
                return;
            }
            baseDatos = nueva;
            XDocument ssdl = EsquemaDesdeSsdl.Leer();
            XNamespace ns = ssdl.Root.Name.Namespace;
            foreach (string tabla in ssdl.Root.Element(ns + "EntityContainer").Elements(ns + "EntitySet")
                .Where(s => s.Attributes().Any(a => a.Name.LocalName == "Type" && a.Value == "Tables")).Select(s => (string)s.Attribute("Name")))
            {
                Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
            }
            foreach (string lote in LotesDelScript().Concat(LotesDelScript())) // dos veces: es idempotente
            {
                Ejecutar(baseDatos, lote);
            }

            // El gestor crea sus contextos con «name=NVEntities»: el AppDomain aparte lleva esa cadena apuntando a la base de prueba
            XDocument config = XDocument.Load(AppDomain.CurrentDomain.SetupInformation.ConfigurationFile);
            config.Root.Element("connectionStrings").ReplaceNodes(new XElement("add", new XAttribute("name", "NVEntities"),
                new XAttribute("providerName", "System.Data.EntityClient"),
                new XAttribute("connectionString", "metadata=res://*/Models.NestoEntities.csdl|res://*/Models.NestoEntities.ssdl|res://*/Models.NestoEntities.msl;" +
                    "provider=System.Data.SqlClient;provider connection string=\"" + Cadena(baseDatos) + "\"")));
            configuracion = Path.Combine(Path.GetTempPath(), nueva + ".config");
            config.Save(configuracion);
            dominio = AppDomain.CreateDomain("PickingTandasLocalDb", null, new AppDomainSetup
            {
                ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
                ConfigurationFile = configuracion
            });
            ejecutor = (EjecutorPickingTandasLocalDb)dominio.CreateInstanceAndUnwrap(
                typeof(EjecutorPickingTandasLocalDb).Assembly.FullName, typeof(EjecutorPickingTandasLocalDb).FullName);
            ejecutor.Preparar(proveedor);
        }

        [ClassCleanup]
        public static void BorrarBase()
        {
            if (dominio != null)
            {
                AppDomain.Unload(dominio);
            }
            if (configuracion != null)
            {
                File.Delete(configuracion);
            }
            if (baseDatos != null)
            {
                SqlConnection.ClearAllPools();
                Ejecutar("master", $"ALTER DATABASE [{baseDatos}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{baseDatos}]");
            }
        }

        private static string Cadena(string catalogo) => SERVIDOR + ";MultipleActiveResultSets=True;Initial Catalog=" + catalogo;

        private static void Ejecutar(string catalogo, string sql)
        {
            using (var conexion = new SqlConnection(Cadena(catalogo)))
            {
                conexion.Open();
                using (var comando = new SqlCommand(sql, conexion))
                {
                    _ = comando.ExecuteNonQuery();
                }
            }
        }

        private static string Leer(string sql)
        {
            using (var conexion = new SqlConnection(Cadena(baseDatos)))
            {
                conexion.Open();
                using (var comando = new SqlCommand(sql, conexion))
                using (SqlDataReader lector = comando.ExecuteReader())
                {
                    var partes = new System.Collections.Generic.List<string>();
                    while (lector.Read())
                    {
                        partes.Add(string.Join(" ", Enumerable.Range(0, lector.FieldCount).Select(i => lector.IsDBNull(i) ? "-" : lector.GetValue(i).ToString().Trim())));
                    }
                    return string.Join(" | ", partes);
                }
            }
        }

        private static int orden;

        /// <summary>Un pedido con una línea del producto P{número}: cuanto mayor <paramref name="antiguedad"/>, más viejo.</summary>
        private static void Pedido(int numero, int cantidad, int antiguedad, int? stock = null, string forma = "VAR", int diasEntrega = 0, bool juntos = false,
            string producto = null, string ruta = "FW")
        {
            string prod = producto ?? "P" + numero;
            Ejecutar(baseDatos, $@"IF NOT EXISTS (SELECT 1 FROM CabPedidoVta WHERE [Número] = {numero})
INSERT INTO CabPedidoVta (Empresa, [Número], [Nº Cliente], Contacto, Fecha, Ruta, IVA, PlazosPago, ServirJunto, Vendedor) VALUES ('1', {numero}, '15191', '0', GETDATE(), '{ruta}', 'G21', 'CONTADO', {(juntos ? 1 : 0)}, 'NV');
SET IDENTITY_INSERT LinPedidoVta ON;
INSERT INTO LinPedidoVta (Empresa, [Número], [Nº Orden], [Nº Cliente], Contacto, TipoLinea, Producto, [Almacén], [Fecha Entrega], Texto, Cantidad, Precio, Bruto, [Base Imponible], Total, [Forma Venta], Estado, Picking, Recoger, [Fecha Modificación], EstadoProducto)
VALUES ('1', {numero}, {++orden}, '15191', '0', 1, '{prod}', 'ALG', DATEADD(day, {diasEntrega}, CAST(GETDATE() AS date)), 'x', {cantidad}, 10, {cantidad * 10}, {cantidad * 10}, {cantidad * 10}, '{forma}', 1, NULL, 0, DATEADD(hour, -{antiguedad}, GETDATE()), 0);
SET IDENTITY_INSERT LinPedidoVta OFF;
INSERT INTO ExtractoProducto (Empresa, [Número], [Almacén], Cantidad, Fecha) VALUES ('1', '{prod}', 'ALG', {stock ?? cantidad}, GETDATE());
INSERT INTO Ubicaciones (Empresa, [Número], [Almacén], Cantidad, Estado) VALUES ('1', '{prod}', 'ALG', {stock ?? cantidad}, 0);");
        }

        [TestInitialize]
        public void Vaciar()
        {
            if (motivoSinProbar != null)
            {
                Assert.Inconclusive(motivoSinProbar);
            }
            Ejecutar(baseDatos, @"DELETE FROM PickingListaDia; DELETE FROM LinPedidoVta; DELETE FROM CabPedidoVta; DELETE FROM ExtractoProducto; DELETE FROM Ubicaciones; DELETE FROM Clientes;
DELETE FROM ContadoresGlobales; DELETE FROM Rutas; DELETE FROM Modificaciones; DELETE FROM EnviosAgencia;
INSERT INTO ContadoresGlobales (Picking) VALUES (1000);
INSERT INTO Clientes (Empresa, [Nº Cliente], Contacto, CodPostal, Estado) VALUES ('1', '15191', '0', '28110', 0);
INSERT INTO Rutas (Empresa, [Número]) VALUES ('1', 'FW'), ('1', '00'), ('1', 'AT'), ('1', '16'), ('1', 'OT');");
        }

        private const string LISTA = "SELECT Pedido, Estado, Tanda, Picking FROM PickingListaDia WHERE Pedido > 0 ORDER BY Orden";
        private const string PICKINGS = "SELECT [Número], Picking, Estado FROM LinPedidoVta ORDER BY [Número], [Nº Orden]";

        [TestMethod]
        public void Cierre_CongelaLaListaYSacaLaPrimeraTanda_YLoQueLlegaDespuesNoSaleHoy()
        {
            Pedido(101, 100, antiguedad: 10);
            Pedido(102, 400, antiguedad: 30);
            Pedido(103, 100, antiguedad: 40);
            Pedido(104, 5, antiguedad: 20, stock: 2, juntos: true);   // «Todo junto» y falta: no sale
            Pedido(105, 7, antiguedad: 5, diasEntrega: 1);            // para otro día

            string texto = ejecutor.Cierre();

            Assert.AreEqual("Tanda 1 de la lista de hoy: 1 pedido, 100 unidades. Quedan 2 pedidos (500 unidades) por sacar en las siguientes tandas.", texto);
            Assert.AreEqual("103 Sacado 1 1001 | 102 Pendiente - - | 101 Pendiente - -", Leer(LISTA), "Por antigüedad, y el 102 no se salta aunque el 101 cabría");
            Assert.AreEqual("101 - 1 | 102 - 1 | 103 1001 1 | 104 - -1 | 105 - 1", Leer(PICKINGS), "El que no sale pasa a pendiente, como en el picking de siempre");

            Pedido(106, 3, antiguedad: 0);
            Assert.AreEqual("Tanda 2 de la lista de hoy: 1 pedido, 400 unidades. Queda 1 pedido (100 unidades) por sacar en las siguientes tandas.", ejecutor.Siguiente(),
                "El que él solo pasa del tope va en una tanda para él solo, entero");
            Assert.AreEqual("Tanda 3 de la lista de hoy: 1 pedido, 100 unidades. No queda nada más por sacar.", ejecutor.Siguiente());
            Assert.AreEqual("No queda nada del picking de hoy.", ejecutor.Siguiente());
            Assert.AreEqual("101 1003 1 | 102 1002 1 | 103 1001 1 | 104 - -1 | 105 - 1 | 106 - 1", Leer(PICKINGS), "El 106, metido después de congelar, no sale hoy");
        }

        [TestMethod]
        public void Tandas_SacanLoMismoQueElPickingDeSiempre()
        {
            void Datos()
            {
                Vaciar();
                Pedido(201, 200, antiguedad: 10, stock: 150);                         // sale en parte
                Pedido(202, 100, antiguedad: 20, producto: "COMUN", stock: 130);
                Pedido(203, 100, antiguedad: 5, producto: "COMUN", stock: 0);         // las 30 que sobran
                Pedido(204, 5, antiguedad: 8, stock: 0);
                Pedido(205, 120, antiguedad: 9);
            }
            string consulta = "SELECT [Número], Cantidad, CASE WHEN Picking > 0 THEN 'sale' ELSE 'no' END, Estado FROM LinPedidoVta ORDER BY [Número], Cantidad, Picking";
            Datos();
            ejecutor.PickingDeSiempre();
            string siempre = Leer(consulta);
            string ubicaciones = Leer("SELECT [Número], Cantidad, Estado FROM Ubicaciones ORDER BY [Número], Cantidad, Estado");
            Datos();
            _ = ejecutor.Cierre();
            while (ejecutor.Siguiente().StartsWith("Tanda"))
            {
            }

            StringAssert.Contains(siempre, "203 30 sale");
            Assert.AreEqual(siempre, Leer(consulta));
            Assert.AreEqual(ubicaciones, Leer("SELECT [Número], Cantidad, Estado FROM Ubicaciones ORDER BY [Número], Cantidad, Estado"));
        }

        [TestMethod]
        public void PedidoSueltoDeLaLista_QuedaSacadoYNoRepite()
        {
            Pedido(301, 340, antiguedad: 10);
            Pedido(302, 340, antiguedad: 9);
            Pedido(303, 10, antiguedad: 8);
            _ = ejecutor.Cierre();

            ejecutor.PickingDeUnPedido(302);

            Assert.AreEqual("301 Sacado 1 1001 | 302 Sacado - 1002 | 303 Pendiente - -", Leer(LISTA));
            StringAssert.StartsWith(ejecutor.Siguiente(), "Tanda 2 de la lista de hoy: 1 pedido, 10 unidades.");
            Assert.AreEqual("301 1001 1 | 302 1002 1 | 303 1003 1", Leer(PICKINGS));
        }

        [TestMethod]
        public void LoQueYaNoPuedeSalir_QuedaSinSalirConSuMotivo_YSaleLaSiguiente()
        {
            Pedido(401, 340, antiguedad: 10);
            Pedido(402, 340, antiguedad: 9);
            Pedido(403, 340, antiguedad: 8);
            _ = ejecutor.Cierre();
            Ejecutar(baseDatos, "UPDATE LinPedidoVta SET [Fecha Entrega] = DATEADD(day, 5, [Fecha Entrega]) WHERE [Número] = 402");

            string texto = ejecutor.Siguiente();

            StringAssert.StartsWith(texto, "Tanda 2 de la lista de hoy: 1 pedido, 340 unidades. No queda nada más por sacar.");
            StringAssert.Contains(texto, "- 402: El pedido 402 no sale: todas sus líneas pendientes tienen fecha de entrega posterior");
            Assert.AreEqual("401 Sacado 1 1001 | 402 SinSalir 2 - | 403 Sacado 2 1002", Leer(LISTA));
        }

        [TestMethod]
        public void SaleHoy_ConFechaDeManana_PasaAHoyYSaleEnLaSiguienteTanda_LaPrimera()
        {
            Pedido(501, 340, antiguedad: 10);
            Pedido(502, 320, antiguedad: 9);
            _ = ejecutor.Cierre();
            Pedido(503, 20, antiguedad: 0, diasEntrega: 1);

            Assert.AreEqual("El pedido 503 sale hoy: irá en la siguiente tanda. Se le ha puesto la fecha de entrega de hoy.", ejecutor.SaleHoy(503));
            _ = ejecutor.SaleHoy(503); // dos veces: sigue siendo una sola fila

            Assert.AreEqual("501 0 | 502 0 | 503 1", Leer("SELECT Pedido, CAST(Urgente AS int) FROM PickingListaDia WHERE Pedido > 0 ORDER BY Orden"));
            StringAssert.Contains(Leer("SELECT Tabla, Nuevo FROM Modificaciones"), "PickingSaleHoy {\"Empresa\":\"1\",\"Pedido\":503");
            StringAssert.StartsWith(ejecutor.Siguiente(), "Tanda 2 de la lista de hoy: 2 pedidos, 340 unidades.");
            Assert.AreEqual("501 1001 1 | 502 1002 1 | 503 1002 1", Leer(PICKINGS));
        }

        [TestMethod]
        public void SaleHoy_AntesDeCongelar_NoCongelaYElCierreAnadeLoDemas()
        {
            Pedido(601, 10, antiguedad: 10);
            Pedido(602, 345, antiguedad: 1);
            _ = ejecutor.SaleHoy(602);

            _ = ejecutor.Cierre();

            Assert.AreEqual("601 Pendiente - - | 602 Sacado 1 1001", Leer("SELECT Pedido, Estado, Tanda, Picking FROM PickingListaDia WHERE Pedido > 0 ORDER BY Pedido"),
                "El urgente va delante aunque sea el más nuevo");
        }

        [TestMethod]
        public void SoloOnline_SoloLosQueTienenTodasSusLineasDeTiendaOnlineOAmazon()
        {
            Pedido(701, 1, antiguedad: 9, forma: "WEB");
            Pedido(702, 1, antiguedad: 8, forma: "STK");
            Pedido(703, 1, antiguedad: 7, forma: "WEB");
            Pedido(703, 1, antiguedad: 7, forma: "VAR", producto: "OTRO");
            Pedido(704, 1, antiguedad: 6);

            Assert.AreEqual("701,702", ejecutor.SoloOnline());
            Assert.AreEqual("701 1001 1 | 702 1001 1 | 703 - 1 | 703 - 1 | 704 - 1", Leer(PICKINGS));
        }

        [TestMethod]
        public void FilaEnTandaDeUnaEjecucionCortada_VuelveAPendienteYSale()
        {
            Pedido(801, 10, antiguedad: 10);
            Ejecutar(baseDatos, "INSERT INTO PickingListaDia (Empresa, Dia, Pedido, Orden, Unidades, Estado, Tanda, Usuario) VALUES ('1', CAST(GETDATE() AS date), 801, 1, 10, 'EnTanda', 1, 'x')");

            StringAssert.StartsWith(ejecutor.Siguiente(), "Tanda 1 de la lista de hoy: 1 pedido");
        }

        [TestMethod]
        public void AvisoEnvioTramitadoHoy_SoloEtiquetadoHoyDesdeAlgete()
        {
            Pedido(901, 1, antiguedad: 10);
            string envio = "INSERT INTO EnviosAgencia (Empresa, Agencia, Pedido, Estado, Fecha, Cliente, Contacto) VALUES ('1', 1, 901, {0}, DATEADD(day, {1}, CAST(GETDATE() AS date)), '15191', '{2}')";
            Ejecutar(baseDatos, string.Format(envio, -1, 0, "0"));
            Ejecutar(baseDatos, string.Format(envio, 1, -1, "0"));
            Ejecutar(baseDatos, string.Format(envio, 4, 0, "0"));
            Ejecutar(baseDatos, string.Format(envio, 1, 0, "2"));
            Assert.IsNull(ejecutor.PedidoConEnvioHoy(), "Pendiente, de ayer, devuelto o a otra dirección");

            Ejecutar(baseDatos, string.Format(envio, 0, 0, "0"));
            Assert.AreEqual(901, ejecutor.PedidoConEnvioHoy());

            Pedido(902, 1, antiguedad: 0);
            string numero = Leer("SELECT MAX(Numero) FROM EnviosAgencia");
            Assert.AreEqual($"Si no cabe en el bulto del envío {numero}, saldrá en un envío independiente y llevará portes.", ejecutor.AvisoSaleHoy(902));
            Assert.IsNotNull(ejecutor.AvisoSaleHoy(901), "También si el envío es del propio pedido");
            Ejecutar(baseDatos, "UPDATE CabPedidoVta SET [Nº Cliente] = '31517' WHERE [Número] = 902; UPDATE EnviosAgencia SET Cliente = '31517'");
            Assert.IsNull(ejecutor.AvisoSaleHoy(902), "Cliente genérico");
        }

        [TestMethod]
        public void SinJob_DosConsultasALaVez_HacenUnaSolaLista()
        {
            Pedido(911, 100, antiguedad: 10);
            Pedido(912, 100, antiguedad: 9);

            System.Threading.Tasks.Task<string>[] dos = Enumerable.Range(0, 2).Select(n => System.Threading.Tasks.Task.Run(() => ejecutor.ListaTrasElCorte())).ToArray();
            System.Threading.Tasks.Task.WaitAll(dos);

            Assert.AreEqual("EnMarcha 2", dos[0].Result);
            Assert.AreEqual("EnMarcha 2", dos[1].Result);
            Assert.AreEqual("0 Congelada | 911 Pendiente | 912 Pendiente", Leer("SELECT Pedido, Estado FROM PickingListaDia ORDER BY Pedido"));
            Assert.AreEqual("911 - 1 | 912 - 1", Leer(PICKINGS), "Consultar no saca nada");
        }

        [TestMethod]
        public void SinNadaQueSacar_QuedaLaMarca_YLoQueLlegaDespuesNoEntra()
        {
            Assert.AreEqual("Terminada 0", ejecutor.ListaTrasElCorte());
            Pedido(921, 10, antiguedad: 0);

            Assert.AreEqual("No queda nada del picking de hoy.", ejecutor.Siguiente());
            Assert.AreEqual("0 Congelada", Leer("SELECT Pedido, Estado FROM PickingListaDia"));
        }
    }

    /// <summary>Lo que corre dentro del AppDomain aparte.</summary>
    public sealed class EjecutorPickingTandasLocalDb : MarshalByRefObject
    {
        private sealed class ConfiguracionProveedor : DbConfiguration
        {
            public ConfiguracionProveedor(Assembly proveedor)
            {
                Type tipo = proveedor.GetType("System.Data.Entity.SqlServer.SqlProviderServices", true);
                SetProviderServices("System.Data.SqlClient", (System.Data.Entity.Core.Common.DbProviderServices)tipo.GetProperty("Instance").GetValue(null));
            }
        }

        public override object InitializeLifetimeService() => null;

        public void Preparar(string rutaProveedor)
        {
            DbConfiguration.SetConfiguration(new ConfiguracionProveedor(Assembly.LoadFrom(rutaProveedor)));
            Database.SetInitializer<NVEntities>(null);
            PickingTandas.LectorValor = clave => clave == PickingTandas.CLAVE_DESDE ? DateTime.Today.ToString("yyyy-MM-dd") : null;
        }

        private static T SinSerializar<T>(Func<T> accion)
        {
            try
            {
                return accion();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(ex.ToString()); // la original no cruza el AppDomain
            }
        }

        public string Cierre() => SinSerializar(() => new ServicioPickingTandas().Cierre("Pruebas").Texto);
        public string Siguiente() => SinSerializar(() => new ServicioPickingTandas().SiguienteTanda("Pruebas").Texto);
        public string SaleHoy(int pedido) => SinSerializar(() => new ServicioPickingTandas().SaleHoy("1", pedido, "Pruebas").Texto);
        public string AvisoSaleHoy(int pedido) => SinSerializar(() => new ServicioPickingTandas().PreguntaSaleHoy("1", pedido).Aviso);

        /// <summary>GET ListaDia con el reloj a las 12 de hoy, en un laborable y sin avisar a nadie.</summary>
        public string ListaTrasElCorte() => SinSerializar(() =>
        {
            ListaDiaPickingDTO lista = new ServicioPickingTandas(ahora: () => DateTime.Today.AddHours(12), esFestivo: d => false, avisarListaBajoDemanda: (t, i) => { }).Lista("Pruebas");
            return lista.EstadoLista + " " + lista.PedidosPendientes;
        });

        public string SoloOnline() => SinSerializar(() => string.Join(",", new ServicioPickingTandas().SoloOnline("Pruebas").Select(p => p.Id).OrderBy(p => p)));

        public void PickingDeSiempre() => SinSerializar(() =>
        {
            NestoAPI.Infraestructure.Picking.PickingJobsService.CrearGestor().SacarPicking(DateTime.Today);
            return 0;
        });

        public void PickingDeUnPedido(int pedido) => SinSerializar(() =>
        {
            NestoAPI.Infraestructure.Picking.PickingJobsService.CrearGestor().SacarPicking("1", pedido);
            return 0;
        });

        public int? PedidoConEnvioHoy() => SinSerializar(() =>
        {
            using (var db = new NVEntities())
            {
                return db.Database.SqlQuery<int?>(AvisoEnvioTramitadoHoy.SQL, new SqlParameter("@cliente", "15191"), new SqlParameter("@contacto", "0"),
                    new SqlParameter("@hoy", DateTime.Today), new SqlParameter("@pedido", (object)0), new SqlParameter("@almacen", "ALG")).FirstOrDefault();
            }
        });
    }
}
