using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Abandono;
using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Infraestructure.PedidosVenta.Anomalias;
using NestoAPI.Infraestructure.Remesas;
using NestoAPI.Models;
using NestoAPI.Models.Picking;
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

namespace NestoAPI.Tests.Infraestructure
{
    /// <summary>
    /// Pedido 934358 (Carlos 30/12/26): el recibo que la remesa retiene por la entrega no es deuda vencida. La regla en memoria (con el gating
    /// de la remesa DE VERDAD, por EF) y la de las consultas a mano, una contra otra sobre los mismos datos en un SQL Server de verdad
    /// (LocalDB; sin ella, Inconclusive), y las consultas que la usan: picking, anomalías del pedido y riesgo de abandono.
    /// EF corre en un AppDomain aparte, como en <see cref="CaminosTodoONadaLocalDbTests"/>.
    /// </summary>
    [TestClass]
    public class ReciboRetenidoPorEntregaLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";
        private const string CLIENTE = "224";
        private static readonly DateTime HOY = new DateTime(2026, 12, 30);
        private static readonly int[] AGENCIAS = { 1, 12, 13 };

        /// <summary>Factura → ¿la retiene la remesa sin que sea culpa del cliente? Todas vencidas el 28/12/26 y con 10 € a deber.</summary>
        private static readonly Dictionary<string, bool> ESPERADO = new Dictionary<string, bool>
        {
            ["TRAMITADO"] = true,
            ["INCIDENT"] = true,
            ["DOSPED"] = true,       // dos pedidos: uno entregado y otro sin confirmar
            ["ENLA3"] = true,        // la factura es de la empresa 3
            ["ENTREGADO"] = false,
            ["DEVUELTO"] = false,
            ["MIXTODEV"] = false,    // un envío tramitado y otro devuelto: manda el peor
            ["CERRADO"] = false,     // cerrado a mano
            ["SINSEGUI"] = false,    // agencia sin seguimiento
            ["ANTESCORTE"] = false,  // envío anterior a la fecha de corte del seguimiento
            ["SINENVIO"] = false,
            ["OTRAEMP"] = false,     // las líneas con ese número de factura son de otra empresa
            ["TRANSFER"] = false,    // transferencia con el envío sin confirmar
            ["IMPAGADO"] = false,    // impagado con el envío sin confirmar
            ["AFAVOR"] = false       // saldo a favor
        };

        private static string baseDatos;
        private static string motivoSinProbar;
        private static Exception errorAlPreparar;
        private static AppDomain dominio;
        private static EjecutorReciboRetenidoLocalDb ejecutor;

        [ClassInitialize]
        public static void CrearBase(TestContext contextoPrueba)
        {
            string rutaProveedor = new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "EntityFramework.SqlServer.dll"),
                Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "NestoAPI", "bin", "EntityFramework.SqlServer.dll"))
            }.FirstOrDefault(File.Exists);
            if (rutaProveedor == null)
            {
                motivoSinProbar = "No está EntityFramework.SqlServer.dll.";
                return;
            }
            try
            {
                baseDatos = "NestoApiTest_Retenido_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se puede probar contra SQL de verdad: " + ex.Message;
                baseDatos = null;
                return;
            }
            try
            {
                XDocument ssdl = EsquemaDesdeSsdl.Leer();
                foreach (string tabla in new[] { "ExtractoCliente", "LinPedidoVta", "EnviosAgencia", "CondPagoClientes" })
                {
                    Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
                }
                Ejecutar(baseDatos, Datos());
                dominio = AppDomain.CreateDomain("ReciboRetenidoLocalDb", null, new AppDomainSetup
                {
                    ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
                    ConfigurationFile = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile
                });
                ejecutor = (EjecutorReciboRetenidoLocalDb)dominio.CreateInstanceAndUnwrap(
                    typeof(EjecutorReciboRetenidoLocalDb).Assembly.FullName, typeof(EjecutorReciboRetenidoLocalDb).FullName);
                ejecutor.Preparar(Cadena(baseDatos), rutaProveedor);
            }
            catch (Exception ex)
            {
                errorAlPreparar = ex;
            }
        }

        private static string Datos()
        {
            string Extracto(string factura, string empresa = "1", string tipo = "2", string formaPago = "RCB", decimal pendiente = 10)
                => $"INSERT dbo.ExtractoCliente (Empresa, [Número], Contacto, Fecha, TipoApunte, [Nº Documento], Efecto, Concepto, Importe, ImportePdte, FechaVto, FormaPago) " +
                   $"VALUES ('{empresa}', '{CLIENTE}', '0', '20261228', '{tipo}', '{factura}', '1', 'x', {pendiente}, {pendiente}, '20261228', '{formaPago}');\n";
            string Linea(string factura, int pedido, string empresa = "1")
                => $"INSERT dbo.LinPedidoVta (Empresa, [Número], [Nº Factura], Estado) VALUES ('{empresa}', {pedido}, '{factura}', 4);\n";
            int numero = 0;
            string Envio(int pedido, int estado, int agencia = 1, string fecha = "20261228")
                => $"INSERT dbo.EnviosAgencia (Empresa, Agencia, Pedido, Estado, Fecha, Cliente) VALUES ('1', {agencia}, {pedido}, {estado}, '{fecha}', '{CLIENTE}'); -- {++numero}\n";

            return Extracto("TRAMITADO") + Linea("TRAMITADO", 101) + Linea("TRAMITADO", 101) + Envio(101, 1)
                + Extracto("INCIDENT") + Linea("INCIDENT", 102) + Envio(102, 3, 12)
                + Extracto("DOSPED") + Linea("DOSPED", 103) + Linea("DOSPED", 104) + Envio(103, 2) + Envio(104, 0, 13)
                + Extracto("ENLA3", "3") + Linea("ENLA3", 105, "3") + Envio(105, 1)
                + Extracto("ENTREGADO") + Linea("ENTREGADO", 106) + Envio(106, 2)
                + Extracto("DEVUELTO") + Linea("DEVUELTO", 107) + Envio(107, 4)
                + Extracto("MIXTODEV") + Linea("MIXTODEV", 108) + Envio(108, 1) + Envio(108, 4)
                + Extracto("CERRADO") + Linea("CERRADO", 109) + Envio(109, 5)
                + Extracto("SINSEGUI") + Linea("SINSEGUI", 110) + Envio(110, 1, 8) + Envio(110, 1, 2) // la 2 no es «12» ni «13»
                + Extracto("ANTESCORTE") + Linea("ANTESCORTE", 111) + Envio(111, 1, 1, "20260531")
                + Extracto("SINENVIO") + Linea("SINENVIO", 112)
                + Extracto("OTRAEMP") + Linea("OTRAEMP", 113, "3") + Envio(113, 1)
                + Extracto("TRANSFER", formaPago: "TRN") + Linea("TRANSFER", 114) + Envio(114, 1)
                + Extracto("IMPAGADO", tipo: "4") + Linea("IMPAGADO", 115) + Envio(115, 1)
                + Extracto("AFAVOR", pendiente: -10) + Linea("AFAVOR", 116) + Envio(116, 1);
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

        private static void Comprobar()
        {
            if (motivoSinProbar != null)
            {
                Assert.Inconclusive(motivoSinProbar);
            }
            if (errorAlPreparar != null)
            {
                Assert.Fail("No se han podido preparar los datos: " + errorAlPreparar);
            }
        }

        private static string[] Retenidas => ESPERADO.Where(e => e.Value).Select(e => e.Key).OrderBy(d => d, StringComparer.Ordinal).ToArray();

        [TestMethod]
        public void Regla_EnMemoriaConElGatingDeLaRemesaYEnSql_LoMismoSobreLosMismosDatos()
        {
            Comprobar();

            CollectionAssert.AreEqual(Retenidas, ejecutor.RetenidasEnMemoria(AGENCIAS, HOY), "En memoria, con GatingEntregaFacturas");
            CollectionAssert.AreEqual(Retenidas, RetenidasEnSql(AGENCIAS), "En la consulta");
        }

        [TestMethod]
        public void Regla_SinAgenciasConSeguimiento_NadaRetenido()
        {
            Comprobar();

            Assert.AreEqual(0, ejecutor.RetenidasEnMemoria(new int[0], HOY).Length);
            Assert.AreEqual(0, RetenidasEnSql(new int[0]).Length, "Si no se pueden leer las agencias, todo cuenta como siempre");
        }

        [TestMethod]
        public void Sql_ConVariasLineasYEnvios_NoRepiteElEfecto()
        {
            Comprobar();

            Assert.AreEqual(ESPERADO.Count, Leer("SELECT RTRIM(e.[Nº Documento]) FROM ExtractoCliente e" +
                SqlReciboRetenidoPorEntrega.Apply("e", "e.FechaVto < @hoy"), AGENCIAS).Length);
        }

        [TestMethod]
        public void Picking_ExtractosPendientes_TodoLoPendiente_YMarcadosSoloLosRetenidos()
        {
            Comprobar();

            string[] pendientes = ejecutor.PendientesDelPicking(CLIENTE, AGENCIAS, HOY);

            CollectionAssert.AreEqual(ESPERADO.Select(e => e.Key + ":" + (e.Value ? "retenido" : "")).OrderBy(d => d, StringComparer.Ordinal).ToArray(), pendientes,
                "Siguen saliendo todos: el recibo retenido es dinero pendiente, pero no vencido");
            CollectionAssert.AreEqual(ESPERADO.Keys.Select(d => d + ":").OrderBy(d => d, StringComparer.Ordinal).ToArray(),
                ejecutor.PendientesDelPicking(CLIENTE, AGENCIAS, new DateTime(2026, 12, 28)), "El día del vencimiento aún no ha vencido ninguno");
        }

        // Los 15 apuntes: 14 de 10 € y uno de −10 € a favor = 130 €; vencido, sin los 4 retenidos = 90 €
        private const decimal PENDIENTE = 130m;
        private const decimal VENCIDO = 90m;

        [TestMethod]
        public void AnomaliasPedido_ElReciboRetenidoEsDeudaPeroNoVencida()
        {
            Comprobar();
            var repositorio = new RepositorioAnomaliasPedidoSql(Cadena(baseDatos)) { AgenciasConSeguimiento = () => AGENCIAS };

            ContextoGrabacion contexto = repositorio.LeerContexto("1", CLIENTE, "0", new List<KeyValuePair<string, string>>(), HOY);

            Assert.AreEqual(PENDIENTE, contexto.DeudaTotal);
            Assert.AreEqual(VENCIDO, contexto.DeudaVencida);
            Assert.AreEqual(2, contexto.DiasVencidoMasAntiguo);
        }

        [TestMethod]
        public void RiesgoAbandono_ElReciboRetenidoEsPendientePeroNoVencido()
        {
            Comprobar();
            using (var conexion = new SqlConnection(Cadena(baseDatos)))
            {
                conexion.Open();
                using (var comando = new SqlCommand(@"
DECLARE @Manana date = DATEADD(day, 1, @Hoy);
DECLARE @Hace12Meses date = DATEADD(month, -12, @Hoy);
SELECT CAST('" + CLIENTE + @"' AS char(10)) Cliente INTO #Cartera;
" + RepositorioRiesgoAbandonoSql.SQL_IMPAGOS_Y_VENCIDO, conexion))
                {
                    _ = comando.Parameters.AddWithValue("@Hoy", HOY);
                    comando.Parameters.AddRange(SqlReciboRetenidoPorEntrega.Parametros(AGENCIAS));
                    using (SqlDataReader lector = comando.ExecuteReader())
                    {
                        Assert.IsTrue(lector.Read());
                        Assert.AreEqual(1, Convert.ToInt32(lector["Impagos12Meses"]));
                        Assert.AreEqual(VENCIDO, Convert.ToDecimal(lector["ImporteVencido"]));
                        Assert.AreEqual(PENDIENTE, Convert.ToDecimal(lector["ImportePendiente"]));
                    }
                }
            }
            StringAssert.Contains(RepositorioRiesgoAbandonoSql.SQL_CARTERA, RepositorioRiesgoAbandonoSql.SQL_IMPAGOS_Y_VENCIDO);
        }

        private static string[] RetenidasEnSql(int[] agencias)
            => Leer("SELECT RTRIM(e.[Nº Documento]) FROM ExtractoCliente e" + SqlReciboRetenidoPorEntrega.Apply("e", "e.FechaVto < @hoy") +
                " WHERE NOT (" + SqlReciboRetenidoPorEntrega.CUENTA + ")", agencias);

        private static string[] Leer(string sql, int[] agencias)
        {
            var filas = new List<string>();
            using (var conexion = new SqlConnection(Cadena(baseDatos)))
            {
                conexion.Open();
                using (var comando = new SqlCommand(sql, conexion))
                {
                    _ = comando.Parameters.AddWithValue("@hoy", HOY);
                    comando.Parameters.AddRange(SqlReciboRetenidoPorEntrega.Parametros(agencias));
                    using (SqlDataReader lector = comando.ExecuteReader())
                    {
                        while (lector.Read())
                        {
                            filas.Add(lector.GetString(0));
                        }
                    }
                }
            }
            return filas.OrderBy(d => d, StringComparer.Ordinal).ToArray();
        }
    }

    /// <summary>Lo que corre dentro del AppDomain aparte: el NVEntities de verdad contra la base de prueba.</summary>
    public sealed class EjecutorReciboRetenidoLocalDb : MarshalByRefObject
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

        public string[] RetenidasEnMemoria(int[] agencias, DateTime hoy)
        {
            using (NVEntities db = Contexto())
            {
                List<ExtractoCliente> vencidos = db.ExtractosCliente.Where(e => e.FechaVto < hoy).ToList();
                var regla = new RecibosRetenidosPorEntrega(db, (empresa, facturas) =>
                    new GatingEntregaFacturas(db, () => agencias).PeorEstadoSinEntregarPorFactura(empresa, facturas).GetAwaiter().GetResult());
                return vencidos.Except(regla.SinRetenidos(vencidos)).Select(e => e.Nº_Documento.Trim()).OrderBy(d => d, StringComparer.Ordinal).ToArray();
            }
        }

        public string[] PendientesDelPicking(string cliente, int[] agencias, DateTime hoy)
        {
            using (NVEntities db = Contexto())
            {
                return RellenadorPrepagosService.LeerPendientes(db, cliente, agencias, hoy)
                    .Select(e => e.documento.Trim() + ":" + (e.retenidoPorEntrega == null ? "" : "retenido"))
                    .OrderBy(d => d, StringComparer.Ordinal).ToArray();
            }
        }
    }
}
