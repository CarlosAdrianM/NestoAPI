using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Abandono;
using NestoAPI.Infraestructure.Cobros.EfectosLiquidados;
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
        private const string OTRO_CLIENTE = "300";
        private const string CLIENTE_RESERVA = "400";
        private static readonly string[] DE_OTROS = { "RETRECTIF", "RETRESERV", "AFAVOR" };

        /// <summary>Factura → ¿la retiene la remesa sin que sea culpa del cliente? Vencidas el 28/12/26 salvo RETTOPE y RETJUSTO, y con 10 € a deber.</summary>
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
            ["AFAVOR"] = false,      // saldo a favor
            // El retorno pendiente (#550), con el envío ya entregado. Hoy es miércoles 30/12/26
            ["RETPEND"] = true,
            ["RETSINSEG"] = true,    // agencia sin seguimiento: el retorno no lo mira
            ["RETAYER"] = true,      // recibido el lunes 28: se espera hasta el jueves 31
            ["RETVARIOS"] = true,    // dos retornos: uno recibido hace mucho y otro sin llegar
            ["RETJUSTO"] = true,     // vencido hace 14 días: el tope es mañana
            ["RETRESERV"] = true,    // su cliente solo tiene un negativo RESERVADO a otro recibo: no es la rectificativa
            ["RETYRECIB"] = false,   // recibido el viernes 25: 3 laborables se cumplen hoy
            ["RETTOPE"] = false,     // vencido hace 15 días: la remesa ya lo gira
            ["RETSINTRA"] = false,   // el envío con retorno está sin tramitar y es de una agencia sin seguimiento
            ["RETDEVUEL"] = false,   // con retorno, pero devuelto: manda la entrega
            ["RETTRANSF"] = false,
            ["RETIMPAG"] = false,
            ["RETRECTIF"] = false    // su cliente tiene la rectificativa hecha (un negativo)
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
                Ejecutar(baseDatos, "CREATE TABLE dbo.CobrosReservados (Empresa char(3), Cliente varchar(10), NumOrdenCobro int, Documento varchar(20), Efecto varchar(10), Estado varchar(20))");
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
            string Extracto(string factura, string empresa = "1", string tipo = "2", string formaPago = "RCB", decimal pendiente = 10,
                string vto = "20261228", string cliente = CLIENTE)
                => $"INSERT dbo.ExtractoCliente (Empresa, [Número], Contacto, Fecha, TipoApunte, [Nº Documento], Efecto, Concepto, Importe, ImportePdte, FechaVto, FormaPago) " +
                   $"VALUES ('{empresa}', '{cliente}', '0', '20261201', '{tipo}', '{factura}', '1', 'x', {pendiente}, {pendiente}, '{vto}', '{formaPago}');\n";
            string Linea(string factura, int pedido, string empresa = "1")
                => $"INSERT dbo.LinPedidoVta (Empresa, [Número], [Nº Factura], Estado) VALUES ('{empresa}', {pedido}, '{factura}', 4);\n";
            int numero = 0;
            string Envio(int pedido, int estado, int agencia = 1, string fecha = "20261228", int retorno = 0, string recibido = null)
                => $"INSERT dbo.EnviosAgencia (Empresa, Agencia, Pedido, Estado, Fecha, Cliente, Retorno, FechaRetornoRecibido) VALUES ('1', {agencia}, {pedido}, {estado}, '{fecha}', '{CLIENTE}', {retorno}, " +
                   (recibido == null ? "NULL" : $"'{recibido}'") + $"); -- {++numero}\n";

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
                + Extracto("AFAVOR", pendiente: -10, cliente: OTRO_CLIENTE) + Linea("AFAVOR", 116) + Envio(116, 1)
                + Extracto("RETPEND") + Linea("RETPEND", 201) + Envio(201, 2, retorno: 1)
                + Extracto("RETSINSEG") + Linea("RETSINSEG", 202) + Envio(202, 1, 8, retorno: 2)
                + Extracto("RETAYER") + Linea("RETAYER", 203) + Envio(203, 2, retorno: 1, recibido: "20261228 11:30")
                + Extracto("RETVARIOS") + Linea("RETVARIOS", 204) + Envio(204, 2, retorno: 1, recibido: "20261201") + Envio(204, 2, retorno: 1)
                + Extracto("RETJUSTO", vto: "20261216") + Linea("RETJUSTO", 205) + Envio(205, 2, retorno: 1)
                + Extracto("RETYRECIB") + Linea("RETYRECIB", 206) + Envio(206, 2, retorno: 1, recibido: "20261225 18:00")
                + Extracto("RETTOPE", vto: "20261215") + Linea("RETTOPE", 207) + Envio(207, 2, retorno: 1)
                + Extracto("RETSINTRA") + Linea("RETSINTRA", 208) + Envio(208, 0, 8, retorno: 1)
                + Extracto("RETDEVUEL") + Linea("RETDEVUEL", 209) + Envio(209, 4, retorno: 1)
                + Extracto("RETTRANSF", formaPago: "TRN") + Linea("RETTRANSF", 210) + Envio(210, 2, retorno: 1)
                + Extracto("RETIMPAG", tipo: "4") + Linea("RETIMPAG", 211) + Envio(211, 2, retorno: 1)
                + Extracto("RETRECTIF", cliente: OTRO_CLIENTE) + Linea("RETRECTIF", 212) + Envio(212, 2, retorno: 1)
                + Extracto("RECTIFIC", tipo: "1", pendiente: -5, vto: "20270115", cliente: OTRO_CLIENTE)
                + Extracto("RETRESERV", cliente: CLIENTE_RESERVA) + Linea("RETRESERV", 213) + Envio(213, 2, retorno: 1)
                + Extracto("COBRORES", tipo: "3", pendiente: -5, vto: "20270115", cliente: CLIENTE_RESERVA)
                + "INSERT dbo.CobrosReservados (Empresa, Cliente, NumOrdenCobro, Documento, Efecto, Estado) SELECT Empresa, RTRIM([Número]), [Nº Orden], 'OTRO', '1', 'Reservado' FROM dbo.ExtractoCliente WHERE [Nº Documento] = 'COBRORES';";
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
        public void Regla_SinAgenciasConSeguimiento_SoloRetieneElRetorno()
        {
            Comprobar();

            // Si no se pueden leer las agencias, la entrega cuenta como siempre; el retorno no depende de ellas
            string[] soloRetorno = Retenidas.Where(d => d.StartsWith("RET")).Concat(new[] { "RETDEVUEL" }).OrderBy(d => d, StringComparer.Ordinal).ToArray();
            CollectionAssert.AreEqual(soloRetorno, ejecutor.RetenidasEnMemoria(new int[0], HOY));
            CollectionAssert.AreEqual(soloRetorno, RetenidasEnSql(new int[0]));
        }

        [TestMethod]
        public void Sql_ConVariasLineasYEnvios_NoRepiteElEfecto()
        {
            Comprobar();

            Assert.AreEqual(ESPERADO.Count + 2, Leer("SELECT RTRIM(e.[Nº Documento]) FROM ExtractoCliente e" +
                SqlReciboRetenidoPorEntrega.Apply("e", "e.FechaVto < @hoy"), AGENCIAS).Length);
        }

        [TestMethod]
        public void Picking_ExtractosPendientes_TodoLoPendiente_YMarcadosSoloLosRetenidos()
        {
            Comprobar();

            string[] pendientes = ejecutor.PendientesDelPicking(CLIENTE, AGENCIAS, HOY);

            CollectionAssert.AreEqual(ESPERADO.Where(e => !DE_OTROS.Contains(e.Key))
                .Select(e => e.Key + ":" + (!e.Value ? "" : e.Key.StartsWith("RET") ? "retorno" : "entrega")).OrderBy(d => d, StringComparer.Ordinal).ToArray(), pendientes,
                "Siguen saliendo todos: el recibo retenido es dinero pendiente, pero no vencido");
            CollectionAssert.AreEqual(new[] { "RETJUSTO:retorno", "RETTOPE:retorno" },
                ejecutor.PendientesDelPicking(CLIENTE, AGENCIAS, new DateTime(2026, 12, 28)).Where(d => !d.EndsWith(":")).ToArray(),
                "El día del vencimiento aún no ha vencido: solo los dos que vencían antes");
        }

        // Los 25 apuntes del cliente, de 10 €; vencido, sin los 4 retenidos por la entrega y los 5 por el retorno
        private const decimal PENDIENTE = 250m;
        private const decimal VENCIDO = 160m;

        [TestMethod]
        public void AnomaliasPedido_ElReciboRetenidoEsDeudaPeroNoVencida()
        {
            Comprobar();
            var repositorio = new RepositorioAnomaliasPedidoSql(Cadena(baseDatos)) { CondicionesRetencion = () => Condiciones(AGENCIAS) };

            ContextoGrabacion contexto = repositorio.LeerContexto("1", CLIENTE, "0", new List<KeyValuePair<string, string>>(), HOY);

            Assert.AreEqual(PENDIENTE, contexto.DeudaTotal);
            Assert.AreEqual(VENCIDO, contexto.DeudaVencida);
            Assert.AreEqual(15, contexto.DiasVencidoMasAntiguo);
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
                    comando.Parameters.AddRange(SqlReciboRetenidoPorEntrega.Parametros(Condiciones(AGENCIAS), HOY));
                    using (SqlDataReader lector = comando.ExecuteReader())
                    {
                        Assert.IsTrue(lector.Read());
                        Assert.AreEqual(2, Convert.ToInt32(lector["Impagos12Meses"]));
                        Assert.AreEqual(VENCIDO, Convert.ToDecimal(lector["ImporteVencido"]));
                        Assert.AreEqual(PENDIENTE, Convert.ToDecimal(lector["ImportePendiente"]));
                    }
                }
            }
            StringAssert.Contains(RepositorioRiesgoAbandonoSql.SQL_CARTERA, RepositorioRiesgoAbandonoSql.SQL_IMPAGOS_Y_VENCIDO);
        }

        private static CondicionesRetencionRemesa Condiciones(int[] agencias)
        {
            var reservas = new List<string>();
            using (var conexion = new SqlConnection(Cadena(baseDatos)))
            {
                conexion.Open();
                using (var comando = new SqlCommand(LectorCobrosReservadosSaldo.SQL_VIVAS, conexion))
                using (SqlDataReader lector = comando.ExecuteReader())
                {
                    while (lector.Read())
                    {
                        reservas.Add($"{lector["Empresa"].ToString().Trim()}|{lector["NumOrdenCobro"]}");
                    }
                }
            }
            Assert.AreEqual(1, reservas.Count);
            return new CondicionesRetencionRemesa { AgenciasConSeguimiento = agencias, CobrosReservadosVivos = reservas };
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
                    comando.Parameters.AddRange(SqlReciboRetenidoPorEntrega.Parametros(Condiciones(agencias), HOY));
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
                    new GatingEntregaFacturas(db, () => agencias).PeorEstadoSinEntregarPorFactura(empresa, facturas).GetAwaiter().GetResult(),
                    leerCondiciones: () => new CondicionesRetencionRemesa { AgenciasConSeguimiento = agencias }, hoy: () => hoy);
                return vencidos.Except(regla.SinRetenidos(vencidos)).Select(e => e.Nº_Documento.Trim()).OrderBy(d => d, StringComparer.Ordinal).ToArray();
            }
        }

        public string[] PendientesDelPicking(string cliente, int[] agencias, DateTime hoy)
        {
            using (NVEntities db = Contexto())
            {
                return RellenadorPrepagosService.LeerPendientes(db, cliente, new CondicionesRetencionRemesa { AgenciasConSeguimiento = agencias }, hoy)
                    .Select(e => e.documento.Trim() + ":" + (e.retenidoPorEntrega == null ? "" : e.retenidoPorEntrega == ReglaReciboRetenidoPorEntrega.TEXTO_RETORNO ? "retorno" : "entrega"))
                    .OrderBy(d => d, StringComparer.Ordinal).ToArray();
            }
        }
    }
}
