using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta;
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
using M = NestoAPI.Models.Constantes.Pedidos.ModosFacturacion;

namespace NestoAPI.Tests.Infraestructure
{
    /// <summary>
    /// NestoAPI#926 (incidencia 1685, pedido 933207): regresión contra un SQL Server DE VERDAD (LocalDB; sin ella, Inconclusive) con el
    /// NVEntities de verdad y los DOS disparadores reproducidos: el bloque <c>if update(PlazosPago)</c> de trgCabPedidoVtaUpd (el SQL de
    /// producción con los nombres de columna exactos) y trgCabPedidoVtaModoFacturacion (Scripts/Issue542_ModoFacturacion.sql). Tablas desde
    /// el SSDL (<see cref="EsquemaDesdeSsdl"/>). Se guarda como el PUT: cabecera entera Modified y luego la regla
    /// (<see cref="ReglaPlazosModoFacturacion"/>, <see cref="GuardadoPlazosModoFacturacion"/>). El escenario de control, SIN el arreglo,
    /// demuestra que los disparadores reproducidos pierden «al completar», así que los demás fallarían sin él.
    /// </summary>
    [TestClass]
    public class PlazosModoFacturacionLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";
        internal static readonly string[] TABLAS = { "CabPedidoVta", "CondPagoClientes" };

        private static string baseDatos;
        private static string motivoSinProbar;
        private static AppDomain dominio;
        private static EjecutorPlazosModoFacturacionLocalDb ejecutor;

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
                baseDatos = "NestoApiTest_Plazos_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
                XDocument ssdl = EsquemaDesdeSsdl.Leer();
                foreach (string tabla in TABLAS)
                {
                    Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
                }
                foreach (string sql in Disparadores())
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
            dominio = AppDomain.CreateDomain("PlazosModoFacturacionLocalDb", null, setup);
            ejecutor = (EjecutorPlazosModoFacturacionLocalDb)dominio.CreateInstanceAndUnwrap(
                typeof(EjecutorPlazosModoFacturacionLocalDb).Assembly.FullName, typeof(EjecutorPlazosModoFacturacionLocalDb).FullName);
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

        private static IEnumerable<string> Disparadores()
        {
            // trgCabPedidoVtaUpd: solo su bloque de plazos, tal cual (la BD de prueba distingue tildes: [Número] en vez de numero)
            yield return @"CREATE TRIGGER dbo.trgCabPedidoVtaUpd ON dbo.CabPedidoVta AFTER UPDATE AS
BEGIN
    SET NOCOUNT ON;
    if update(PlazosPago) begin
      if (select count(*) from condpagoclientes as c inner join inserted as cab on c.empresa=cab.empresa and c.[nº cliente]=cab.[nº cliente] and c.contacto=cab.contactocobro where c.plazospago=cab.plazospago)=0
        update cabpedidovta set mantenerjunto=1 from cabpedidovta as c inner join inserted as i on c.empresa=i.empresa and i.[Número]=c.[Número] and (i.plazospago<>'contado' and i.plazospago<>'cr') and i.[Periodo Facturacion]<>'FDM'
      else
        update cabpedidovta set mantenerjunto=0 from cabpedidovta as c inner join inserted as i on c.empresa=i.empresa and i.[Número]=c.[Número]
    end
END";
            // trgCabPedidoVtaModoFacturacion, el de Scripts/Issue542_ModoFacturacion.sql
            yield return @"CREATE TRIGGER dbo.trgCabPedidoVtaModoFacturacion ON dbo.CabPedidoVta
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF UPDATE(MantenerJunto) AND NOT UPDATE(ModoFacturacion)
    BEGIN
        UPDATE c SET ModoFacturacion = CASE WHEN i.MantenerJunto = 1 THEN 2 ELSE 1 END
        FROM dbo.CabPedidoVta c
            INNER JOIN inserted i ON i.Empresa = c.Empresa AND i.Número = c.Número
            INNER JOIN deleted d ON d.Empresa = i.Empresa AND d.Número = i.Número
        WHERE i.MantenerJunto <> d.MantenerJunto
          AND i.ModoFacturacion IN (1, 2)
          AND i.ModoFacturacion <> CASE WHEN i.MantenerJunto = 1 THEN 2 ELSE 1 END;

        UPDATE c SET MantenerJunto = 0
        FROM dbo.CabPedidoVta c
            INNER JOIN inserted i ON i.Empresa = c.Empresa AND i.Número = c.Número
            INNER JOIN deleted d ON d.Empresa = i.Empresa AND d.Número = i.Número
        WHERE i.MantenerJunto = 1 AND d.MantenerJunto = 0
          AND i.ModoFacturacion = 3;
    END
END";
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
        public void Control_SinElArreglo_LosDisparadoresPierdenAlCompletar() => Escenario(nameof(Control_SinElArreglo_LosDisparadoresPierdenAlCompletar));

        [TestMethod]
        public void Pedido933207_AlCompletarConPlazosDeLaFichaIguales_SeConserva() => Escenario(nameof(Pedido933207_AlCompletarConPlazosDeLaFichaIguales_SeConserva));

        [TestMethod]
        public void AlCompletarConPlazosQueCambianAUnosDeLaFicha_SeConserva() => Escenario(nameof(AlCompletarConPlazosQueCambianAUnosDeLaFicha_SeConserva));

        [TestMethod]
        public void SinInformarPorEntregas_PlazosQueNoSonDeLaFichaIguales_QuedaAlCompletar() => Escenario(nameof(SinInformarPorEntregas_PlazosQueNoSonDeLaFichaIguales_QuedaAlCompletar));

        [TestMethod]
        public void PorEntregasConPlazosDeLaFichaIguales_SigueIgual() => Escenario(nameof(PorEntregasConPlazosDeLaFichaIguales_SigueIgual));
    }

    /// <summary>Lo que corre en el AppDomain aparte: el NVEntities de verdad contra la base de prueba.</summary>
    public sealed class EjecutorPlazosModoFacturacionLocalDb : MarshalByRefObject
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
        private const string CLIENTE = "35527";
        private const int PEDIDO = 933207;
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
            ComprobacionModoFacturacionGuardado.Registrador = e => registradas.Add(e);
        }

        private NVEntities Contexto()
        {
            var db = new NVEntities(new EntityConnection(metadatos, new SqlConnection(cadena), true), true);
            db.Configuration.LazyLoadingEnabled = false;
            db.Configuration.ProxyCreationEnabled = false;
            return db;
        }

        public string Escenario(string nombre)
        {
            registradas.Clear();
            try
            {
                Sql("DELETE FROM dbo.CabPedidoVta");
                Sql("DELETE FROM dbo.CondPagoClientes");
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

        /// <summary>Ficha con 1/30 en el contacto de cobro 0 (como el 35527/0 del pedido 933207).</summary>
        private void Ficha(string plazos = "1/30") =>
            Sql("INSERT INTO dbo.CondPagoClientes (Empresa, [Nº Cliente], Contacto, FormaPago, PlazosPago, ImporteMínimo) VALUES (@p0, @p1, '0', 'TRN', @p2, 0)",
                EMPRESA, CLIENTE, plazos);

        private void Pedido(string plazos, byte modo, bool mantenerJunto) =>
            Sql("INSERT INTO dbo.CabPedidoVta (Empresa, [Número], [Nº Cliente], Contacto, ContactoCobro, PlazosPago, [Periodo Facturacion], [Forma Pago], " +
                "ModoFacturacion, MantenerJunto, ModoServicio, Usuario) VALUES (@p0, @p1, @p2, '0', '0', @p3, 'NRM', 'TRN', @p4, @p5, 4, 'prueba')",
                EMPRESA, PEDIDO, CLIENTE, plazos, modo, mantenerJunto);

        private (byte? Modo, bool MantenerJunto) Guardado()
        {
            using (var conexion = new SqlConnection(cadena))
            using (var comando = new SqlCommand("SELECT ModoFacturacion, MantenerJunto FROM dbo.CabPedidoVta WHERE Empresa = @p0 AND [Número] = @p1", conexion))
            {
                _ = comando.Parameters.AddWithValue("@p0", EMPRESA);
                _ = comando.Parameters.AddWithValue("@p1", PEDIDO);
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    _ = r.Read();
                    return (r.IsDBNull(0) ? (byte?)null : r.GetByte(0), r.GetBoolean(1));
                }
            }
        }

        /// <summary>
        /// Como el PUT: lee la cabecera, la pisa con lo que manda el cliente, la marca entera Modified y guarda. Con <paramref name="conArreglo"/>,
        /// por la regla y el guardado de NestoAPI#926; sin él, como antes. Devuelve el aviso de la red de seguridad.
        /// </summary>
        private async Task<AvisoPedidoDTO> GuardarComoElPut(string plazosNuevos, bool modoInformado, byte? modoQueManda, bool mantenerJuntoQueManda, bool conArreglo)
        {
            using (NVEntities db = Contexto())
            {
                CabPedidoVta cab = db.CabPedidoVtas.Single(c => c.Empresa == EMPRESA && c.Número == PEDIDO);
                string plazosGuardados = cab.PlazosPago;
                // NormalizarModoFacturacion: sin informar, el efectivo de lo guardado; informado, mantenerJunto derivado
                byte modo = modoInformado ? modoQueManda.Value : M.Efectivo(cab.ModoFacturacion, mantenerJuntoQueManda);
                bool mantenerJunto = modoInformado ? M.EsAlCompletar(modo) : mantenerJuntoQueManda;
                cab.PlazosPago = plazosNuevos;
                cab.Comentarios = "modificado";
                DecisionPlazosModoFacturacion decision = null;
                if (conArreglo)
                {
                    decision = ReglaPlazosModoFacturacion.Decidir(plazosGuardados, plazosNuevos, cab.Periodo_Facturacion, modoInformado, modo, mantenerJunto,
                        () => db.CondPagoClientes.Any(c => c.Empresa == EMPRESA && c.Nº_Cliente == CLIENTE && c.Contacto == "0" && c.PlazosPago == plazosNuevos));
                    modo = decision.ModoFacturacion;
                    mantenerJunto = decision.MantenerJunto;
                }
                cab.ModoFacturacion = modo;
                cab.MantenerJunto = mantenerJunto;
                db.Entry(cab).State = EntityState.Modified;
                if (conArreglo)
                {
                    GuardadoPlazosModoFacturacion.AplicarAlSet(db, cab, decision);
                }
                await GuardadoPlazosModoFacturacion.Guardar(db, async () => _ = await db.SaveChangesAsync().ConfigureAwait(false),
                    GuardadoPlazosModoFacturacion.TrasGuardar(db, EMPRESA, PEDIDO, decision)).ConfigureAwait(false);
                return await ComprobacionModoFacturacionGuardado.Comprobar(db, EMPRESA, PEDIDO, modo, plazosNuevos, "prueba").ConfigureAwait(false);
            }
        }

        private async Task Control_SinElArreglo_LosDisparadoresPierdenAlCompletar()
        {
            Ficha();
            Pedido("1/30", M.POR_ENTREGAS, false);

            AvisoPedidoDTO aviso = await GuardarComoElPut("1/30", true, M.AL_COMPLETAR, true, conArreglo: false).ConfigureAwait(false);

            (byte? modo, bool mj) = Guardado();
            Assert.AreEqual((byte)M.POR_ENTREGAS, modo, "Lo que pasaba en el 933207: el disparador lo devuelve a «por entregas»");
            Assert.IsFalse(mj);
            // La red de seguridad lo ve
            Assert.IsNotNull(aviso);
            Assert.AreEqual(ReglaPlazosModoFacturacion.TIPO_AVISO_MODO_NO_GUARDADO, aviso.Tipo);
            Assert.AreEqual(1, registradas.Count);
            StringAssert.StartsWith(registradas[0].Message, "[Modo de facturación no guardado] Pedido 933207 (empresa 1): pedido «Al completar el pedido», guardado «Por entregas»");
        }

        private async Task Pedido933207_AlCompletarConPlazosDeLaFichaIguales_SeConserva()
        {
            Ficha();
            Pedido("1/30", M.POR_ENTREGAS, false);

            AvisoPedidoDTO aviso = await GuardarComoElPut("1/30", true, M.AL_COMPLETAR, true, conArreglo: true).ConfigureAwait(false);

            (byte? modo, bool mj) = Guardado();
            Assert.AreEqual((byte)M.AL_COMPLETAR, modo);
            Assert.IsTrue(mj);
            Assert.IsNull(aviso);
            Assert.AreEqual(0, registradas.Count, string.Join(" | ", registradas.Select(e => e.Message)));
        }

        private async Task AlCompletarConPlazosQueCambianAUnosDeLaFicha_SeConserva()
        {
            Ficha();
            Pedido("30/60", M.POR_ENTREGAS, false);

            AvisoPedidoDTO aviso = await GuardarComoElPut("1/30", true, M.AL_COMPLETAR, true, conArreglo: true).ConfigureAwait(false);

            (byte? modo, bool mj) = Guardado();
            Assert.AreEqual((byte)M.AL_COMPLETAR, modo, "Se reescribe en la misma transacción tras el disparador");
            Assert.IsTrue(mj);
            Assert.IsNull(aviso);
            Assert.AreEqual(0, registradas.Count, string.Join(" | ", registradas.Select(e => e.Message)));
            using (var conexion = new SqlConnection(cadena))
            using (var comando = new SqlCommand("SELECT RTRIM(PlazosPago) FROM dbo.CabPedidoVta", conexion))
            {
                conexion.Open();
                Assert.AreEqual("1/30", (string)comando.ExecuteScalar(), "Los plazos nuevos sí se guardan");
            }
        }

        private async Task SinInformarPorEntregas_PlazosQueNoSonDeLaFichaIguales_QuedaAlCompletar()
        {
            Ficha();
            Pedido("30/60/90", M.POR_ENTREGAS, false);

            AvisoPedidoDTO aviso = await GuardarComoElPut("30/60/90", false, null, false, conArreglo: true).ConfigureAwait(false);

            (byte? modo, bool mj) = Guardado();
            Assert.AreEqual((byte)M.AL_COMPLETAR, modo, "Lo que hacía el disparador, ahora lo hace la API");
            Assert.IsTrue(mj);
            Assert.IsNull(aviso);
        }

        private async Task PorEntregasConPlazosDeLaFichaIguales_SigueIgual()
        {
            Ficha();
            Pedido("1/30", M.AL_COMPLETAR, true);

            AvisoPedidoDTO aviso = await GuardarComoElPut("1/30", true, M.POR_ENTREGAS, false, conArreglo: true).ConfigureAwait(false);

            (byte? modo, bool mj) = Guardado();
            Assert.AreEqual((byte)M.POR_ENTREGAS, modo);
            Assert.IsFalse(mj);
            Assert.IsNull(aviso);
        }
    }
}
