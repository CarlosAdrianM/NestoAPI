using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Contadores;
using NestoAPI.Infraestructure.ExtractosProducto;
using NestoAPI.Infraestructure.Agencias.Perdidos;
using NestoAPI.Infraestructure.Kits;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.Kits;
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
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace NestoAPI.Tests.Infraestructure
{
    /// <summary>
    /// Incidencia 1629, capa 2 (11/12/26): los PRIMEROS caminos migrados al núcleo «todo o nada», contra un SQL Server DE VERDAD (LocalDB; sin
    /// ella, Inconclusive) y con el NVEntities de verdad (el modelo del EDMX). Las tablas se crean a partir del SSDL del propio EDMX (mismas
    /// columnas, tipos y nulos; sin claves ajenas ni disparadores de producción). Para provocar un fallo a mitad hay una tabla
    /// <c>FallosProvocados</c>: con una fila, un disparador de prueba lanza un error (o deshace un cambio) en ese punto, y
    /// <c>prdExtrProducto</c> es un doble que hace lo mismo que el de verdad al fallar (RAISERROR + su propio ROLLBACK + RETURN -1).
    /// En cada camino: el camino feliz guarda lo mismo que antes, un fallo a mitad no deja NADA guardado y la postcondición deshace.
    /// EF corre en un AppDomain aparte, como en <see cref="UnidadDeTrabajoLocalDbTests"/>.
    /// </summary>
    [TestClass]
    public class CaminosTodoONadaLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";

        /// <summary>Las tablas del EDMX que tocan los caminos migrados (nombre del EntitySet del SSDL).</summary>
        internal static readonly string[] TABLAS = { "Clientes", "Modificaciones", "CCC", "PersonasContactoCliente", "PreExtrProducto", "Ubicaciones",
            "DiariosProducto", "ContadoresGlobales", "CabPedidoVta", "LinPedidoVta", "Prepagos", "PagosTPV", "PagosTPV_Efectos", "EnviosHistoria",
            "Productos", "ExtractoProducto", "CódigosPostales", "Eventos", "EventosInscripciones",
            "ExtractoCliente", "VendedoresClienteGrupoProducto", "CabFacturaVta",
            "CentrosCoste", "FormasVenta", "FormasPago", "Vendedores", "Rutas", "ParámetrosIVA",
            "EnviosAgencia", "ExtractoProveedor", "CabAlquileres", "PreContabilidad", "AgenciasTransporte", "ParámetrosUsuario" };

        private static string baseDatos;
        private static string motivoSinProbar;
        private static AppDomain dominio;
        private static EjecutorCaminosTodoONadaLocalDb ejecutor;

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
                baseDatos = "NestoApiTest_Caminos_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
                XDocument ssdl = EsquemaDesdeSsdl.Leer();
                foreach (string tabla in TABLAS)
                {
                    Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
                }
                // La tabla de las anulaciones pendientes, con el CREATE del propio script (que así también se prueba)
                foreach (string lote in LotesDelScript("ClientesAnulacionPendiente.sql"))
                {
                    Ejecutar(baseDatos, lote);
                    Ejecutar(baseDatos, lote); // idempotente
                }
                foreach (string sql in ObjetosDePrueba())
                {
                    Ejecutar(baseDatos, sql);
                }
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se pueden probar los caminos contra SQL de verdad: " + ex.Message;
                baseDatos = null;
                return;
            }
            var setup = new AppDomainSetup
            {
                ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
                ConfigurationFile = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile
            };
            dominio = AppDomain.CreateDomain("CaminosTodoONadaLocalDb", null, setup);
            ejecutor = (EjecutorCaminosTodoONadaLocalDb)dominio.CreateInstanceAndUnwrap(
                typeof(EjecutorCaminosTodoONadaLocalDb).Assembly.FullName, typeof(EjecutorCaminosTodoONadaLocalDb).FullName);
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

        /// <summary>Lo que no viene del EDMX: Almacenes (ControlUbicaciones está fuera), los fallos provocados y el doble de prdExtrProducto.</summary>
        private static IEnumerable<string> ObjetosDePrueba()
        {
            yield return "CREATE TABLE dbo.Almacenes (Empresa char(3) NOT NULL, [Número] char(3) NOT NULL, ControlUbicaciones bit NOT NULL)";
            yield return "CREATE TABLE dbo.FallosProvocados (Que nvarchar(100) NOT NULL)";
            // Nesto#669: las tablas maestras que no están en el EDMX (las columnas que lee LectorCodigosMaestrosSql)
            yield return "CREATE TABLE dbo.Delegaciones (Empresa char(3) NOT NULL, [Número] char(3) NOT NULL, [Descripción] varchar(50) NULL)";
            yield return "CREATE TABLE dbo.Departamentos (Empresa char(3) NOT NULL, [Delegación] char(3) NOT NULL, [Número] char(3) NOT NULL, [Descripción] varchar(50) NULL)";
            // Cambio de año de las series (30/12/26): la tabla no está en el EDMX; el disparador hace lo que se dijo que hace el de producción
            yield return "CREATE TABLE dbo.Series (Empresa char(3) NOT NULL, [Número] char(2) NOT NULL, [Descripción] varchar(50) NULL, [Factura Inicial] char(10) NULL, Contador char(10) NULL, NoComprobarFacturaPosterior bit NOT NULL DEFAULT (0), PRIMARY KEY (Empresa, [Número]))";
            yield return @"CREATE TRIGGER trgSeriesUpdateFacturaInicial ON dbo.Series AFTER UPDATE AS
IF UPDATE([Factura Inicial]) UPDATE s SET Contador = s.[Factura Inicial] FROM dbo.Series s INNER JOIN inserted i ON i.Empresa = s.Empresa AND i.[Número] = s.[Número] WHERE s.Contador < s.[Factura Inicial]";
            yield return "CREATE TABLE dbo.TiposRuta (Empresa char(3) NOT NULL, [Número] char(3) NOT NULL, [Descripción] varchar(50) NULL)";
            yield return "CREATE TABLE dbo.TiposApunte ([Número] char(3) NOT NULL, [Descripción] varchar(50) NULL)";
            yield return "CREATE TABLE dbo.Diarios (Empresa char(3) NOT NULL, [Número] char(10) NOT NULL, [Descripción] varchar(50) NULL, Estado smallint NULL)";
            // Incidencia 1762 (23/12/26): la clave ajena de producción, que es la que rechaza la ficha si se escribe antes que su código postal
            yield return "IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE parent_object_id = OBJECT_ID('dbo.CódigosPostales')) ALTER TABLE dbo.CódigosPostales ADD CONSTRAINT PK_CodigosPostales_Prueba PRIMARY KEY (Empresa, [Número])";
            yield return "ALTER TABLE dbo.Clientes ADD CONSTRAINT FK_Clientes_CódigosPostales FOREIGN KEY (Empresa, CodPostal) REFERENCES dbo.CódigosPostales (Empresa, [Número])";
            // Envíos perdidos (17/12/26): la tabla de Scripts/EnviosAgenciaPerdidos.sql (las columnas que escribe la API) y un apunte de prueba del asiento
            yield return @"CREATE TABLE dbo.EnviosAgenciaPerdidos (Envio int NOT NULL PRIMARY KEY, Empresa char(3) NOT NULL, Pedido int NOT NULL,
    Cliente varchar(10) NOT NULL, Contacto varchar(3) NOT NULL, Agencia int NOT NULL, Solucion varchar(10) NOT NULL, Estado varchar(12) NOT NULL,
    FechaEnvio datetime NULL, Coste decimal(18, 2) NOT NULL DEFAULT (0), CuentaCoste varchar(10) NULL, NotaReposicion int NULL, AsientoCoste int NULL,
    AsientoDeshecho int NULL, Rectificativa varchar(10) NULL, EfectosRetenidos nvarchar(max) NULL, EfectosLiberados datetime NULL,
    Lineas nvarchar(max) NULL, Aparecido varchar(16) NULL, Motivo nvarchar(255) NULL, UsuarioRegistro varchar(50) NOT NULL,
    FechaRegistro datetime NOT NULL DEFAULT (GETDATE()), UsuarioAparecido varchar(50) NULL, FechaAparecido datetime NULL)";
            yield return "CREATE TABLE dbo.AsientosPrueba (Diario char(10) NOT NULL, Cuenta varchar(10) NOT NULL, Debe decimal(18, 2) NOT NULL, Haber decimal(18, 2) NOT NULL)";
            // NestoAPI#849: el pedido guardado en el enlace, fuera del EDMX (Scripts/Issue849_PagosTPV_Pedido.sql)
            yield return "ALTER TABLE dbo.PagosTPV ADD EmpresaPedido nvarchar(2) NULL, Pedido int NULL";
            yield return @"CREATE TRIGGER dbo.trgPruebaModificaciones ON dbo.Modificaciones AFTER INSERT AS
IF EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = 'Modificaciones') RAISERROR('Fallo provocado al apuntar el rastro', 16, 1)";
            // «Clientes»: el UPDATE falla. «Clientes revierte»: el UPDATE no falla pero lo deja como estaba (para la postcondición).
            yield return @"CREATE TRIGGER dbo.trgPruebaClientes ON dbo.Clientes AFTER UPDATE AS
BEGIN
    IF EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = 'Clientes') RAISERROR('Fallo provocado al guardar la ficha', 16, 1)
    IF EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = 'Clientes revierte')
        UPDATE c SET ContactoDefecto = d.ContactoDefecto, ClientePrincipal = d.ClientePrincipal, [CIF/NIF] = d.[CIF/NIF]
        FROM dbo.Clientes c INNER JOIN deleted d ON d.Empresa = c.Empresa AND d.[Nº Cliente] = c.[Nº Cliente] AND d.Contacto = c.Contacto
END";
            // El doble de prdExtrProducto: al fallar hace lo que el de verdad (RAISERROR, su ROLLBACK y RETURN -1); al ir bien, borra lo
            // que contabiliza (estado >= 0). «sin borrar»: devuelve 1 sin contabilizar nada. «devuelve 0»: no lanza, pero devuelve 0.
            yield return @"CREATE PROCEDURE dbo.prdExtrProducto @Empresa char(3), @Diario char(10), @Usuario varchar(30) = NULL AS
BEGIN TRANSACTION
IF EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = 'prdExtrProducto')
BEGIN
    RAISERROR('No se han podido insertar los productos en la tabla ubicaciones', 11, 1)
    ROLLBACK
    RETURN -1
END
IF EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = 'prdExtrProducto devuelve 0')
BEGIN
    COMMIT TRANSACTION
    RETURN 0
END
IF NOT EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = 'prdExtrProducto sin borrar')
    DELETE FROM dbo.PreExtrProducto WHERE Empresa = @Empresa AND Diario = @Diario AND Estado >= 0
COMMIT TRANSACTION
RETURN 1";
        }

        /// <summary>Los lotes de un script del repositorio, sin el USE NV ni los GRANT (la cuenta de la API no existe aquí).</summary>
        private static IEnumerable<string> LotesDelScript(string nombre)
        {
            string ruta = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "Scripts", nombre));
            return System.Text.RegularExpressions.Regex.Split(File.ReadAllText(ruta), @"^\s*GO\s*$", System.Text.RegularExpressions.RegexOptions.Multiline)
                .Where(l => l.Contains("CREATE TABLE")).ToList();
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

        // Entrega por defecto (RepositorioContactoDefecto.Guardar)
        [TestMethod]
        public void ContactoDefecto_Bien_GuardaLaFichaYElRastro() => Escenario(nameof(ContactoDefecto_Bien_GuardaLaFichaYElRastro));

        [TestMethod]
        public void ContactoDefecto_FallaElRastro_NoQuedaNada() => Escenario(nameof(ContactoDefecto_FallaElRastro_NoQuedaNada));

        [TestMethod]
        public void ContactoDefecto_NoQuedaEscrito_LaPostcondicionDeshace() => Escenario(nameof(ContactoDefecto_NoQuedaEscrito_LaPostcondicionDeshace));

        // Dirección de facturación (RepositorioDireccionFacturacion.Guardar y PropagarNif)
        [TestMethod]
        public void DireccionFacturacion_Bien_CambiaLaPrincipalConSuEntregaYRastro() => Escenario(nameof(DireccionFacturacion_Bien_CambiaLaPrincipalConSuEntregaYRastro));

        [TestMethod]
        public void DireccionFacturacion_FallaElRastro_LaPrincipalSigueSiendoLaDeAntes() => Escenario(nameof(DireccionFacturacion_FallaElRastro_LaPrincipalSigueSiendoLaDeAntes));

        [TestMethod]
        public void DireccionFacturacion_ContactoQueYaNoExiste_ElMismo409YNoSeQuitaNada() => Escenario(nameof(DireccionFacturacion_ContactoQueYaNoExiste_ElMismo409YNoSeQuitaNada));

        [TestMethod]
        public void DireccionFacturacion_OtraPrincipalALaVez_LaPostcondicionDeshace() => Escenario(nameof(DireccionFacturacion_OtraPrincipalALaVez_LaPostcondicionDeshace));

        // Incidencia 1762 (23/12/26): modificar una ficha con un código postal que no existe (GestorClientes.AsegurarCodigoPostal)
        [TestMethod]
        public void CodigoPostalNuevoAlModificar_ConLaEmpresaDeLaFicha_SeGuardaAntesQueLaFicha() => Escenario(nameof(CodigoPostalNuevoAlModificar_ConLaEmpresaDeLaFicha_SeGuardaAntesQueLaFicha));

        [TestMethod]
        public void CodigoPostalNuevoAlModificar_ConLaEmpresaSinRelleno_ElMotivoDelFallo() => Escenario(nameof(CodigoPostalNuevoAlModificar_ConLaEmpresaSinRelleno_ElMotivoDelFallo));

        [TestMethod]
        public void PropagarNif_Bien_CopiaElNifYElRastro() => Escenario(nameof(PropagarNif_Bien_CopiaElNifYElRastro));

        [TestMethod]
        public void PropagarNif_FallaElRastro_SiguenSinNif() => Escenario(nameof(PropagarNif_FallaElRastro_SiguenSinNif));

        // Copiar los datos del principal (ServicioGestorClientes.CopiarDatosDelPrincipal)
        [TestMethod]
        public void CopiaPrincipal_Bien_CopiaCuentasYPersonasYAsignaElCcc() => Escenario(nameof(CopiaPrincipal_Bien_CopiaCuentasYPersonasYAsignaElCcc));

        [TestMethod]
        public void CopiaPrincipal_FallaElSegundoGuardado_NoQuedaNiLaCuentaNiLasPersonas() => Escenario(nameof(CopiaPrincipal_FallaElSegundoGuardado_NoQuedaNiLaCuentaNiLasPersonas));

        // Montar kit (UbicacionService.PersistirMontarKit)
        [TestMethod]
        public void MontarKit_Bien_DevuelveElTraspasoYContabiliza() => Escenario(nameof(MontarKit_Bien_DevuelveElTraspasoYContabiliza));

        [TestMethod]
        public void MontarKit_FallaPrdExtrProductoConSuRollback_DevuelveCeroYNoQuedaNada() => Escenario(nameof(MontarKit_FallaPrdExtrProductoConSuRollback_DevuelveCeroYNoQuedaNada));

        [TestMethod]
        public void MontarKit_LineasSinContabilizar_LaPostcondicionDeshaceYDevuelveCero() => Escenario(nameof(MontarKit_LineasSinContabilizar_LaPostcondicionDeshaceYDevuelveCero));

        // Crear y contabilizar un diario con su propio contexto (ServicioExtractoProducto.CrearLineasYContabilizarDiario)
        [TestMethod]
        public void ExtractoProducto_Bien_ContabilizaYDevuelveLoDelProcedimiento() => Escenario(nameof(ExtractoProducto_Bien_ContabilizaYDevuelveLoDelProcedimiento));

        [TestMethod]
        public void ExtractoProducto_FallaElProcedimiento_RelanzaYNoQuedanLasLineas() => Escenario(nameof(ExtractoProducto_FallaElProcedimiento_RelanzaYNoQuedanLasLineas));

        [TestMethod]
        public void ExtractoProducto_DevuelveCeroSinLanzar_DevuelveCeroYNoQuedanLasLineas() => Escenario(nameof(ExtractoProducto_DevuelveCeroSinLanzar_DevuelveCeroYNoQuedanLasLineas));

        // NestoAPI#693: el evento de «promesa en riesgo» de ContabilizarDiario se programa solo si se confirma la transacción (11/12/26)
        [TestMethod]
        public void PromesaRiesgo_TransaccionDelLlamanteDeshecha_NoSeProgramaNada() => Escenario(nameof(PromesaRiesgo_TransaccionDelLlamanteDeshecha_NoSeProgramaNada));

        [TestMethod]
        public void PromesaRiesgo_TransaccionDelLlamanteConfirmada_SeProgramaUnaVezTrasElCommit() => Escenario(nameof(PromesaRiesgo_TransaccionDelLlamanteConfirmada_SeProgramaUnaVezTrasElCommit));

        [TestMethod]
        public void PromesaRiesgo_SinTransaccion_SeProgramaAlMomentoComoAntes() => Escenario(nameof(PromesaRiesgo_SinTransaccion_SeProgramaAlMomentoComoAntes));

        [TestMethod]
        public void PromesaRiesgo_NucleoConfirma_SeProgramaUnaVez() => Escenario(nameof(PromesaRiesgo_NucleoConfirma_SeProgramaUnaVez));

        [TestMethod]
        public void PromesaRiesgo_NucleoDeshacePorLaPostcondicion_NoSePrograma() => Escenario(nameof(PromesaRiesgo_NucleoDeshacePorLaPostcondicion_NoSePrograma));

        [TestMethod]
        public void PromesaRiesgo_TransaccionAmbienteSinCompletar_NoSePrograma() => Escenario(nameof(PromesaRiesgo_TransaccionAmbienteSinCompletar_NoSePrograma));

        [TestMethod]
        public void PromesaRiesgo_TransaccionAmbienteCompletada_SeProgramaUnaVez() => Escenario(nameof(PromesaRiesgo_TransaccionAmbienteCompletada_SeProgramaUnaVez));

        // Carlos 14/12/26: el enlace PENDIENTE sigue a las líneas (TrasladoPrepagos.SiQuedaSinLineas) y su cobro posterior va al destino
        [TestMethod]
        public void EnlacePendiente_OrigenVacio_PasaAlDestinoConRastro_YSuCobroVaAlDestino() => Escenario(nameof(EnlacePendiente_OrigenVacio_PasaAlDestinoConRastro_YSuCobroVaAlDestino));

        [TestMethod]
        public void EnlacePendiente_OrigenConLineasVivas_SeQueda() => Escenario(nameof(EnlacePendiente_OrigenConLineasVivas_SeQueda));

        [TestMethod]
        public void EnlacePendiente_TransaccionDeshecha_NoSeMueveNada() => Escenario(nameof(EnlacePendiente_TransaccionDeshecha_NoSeMueveNada));

        // Envíos perdidos (17/12/26): registrar la reposición (nota + asiento + fila + historia + rastro) es todo o nada
        [TestMethod]
        public void EnvioPerdido_Bien_NotaFilaHistoriaYAsiento() => Escenario(nameof(EnvioPerdido_Bien_NotaFilaHistoriaYAsiento));

        [TestMethod]
        public void EnvioPerdido_FallaElRastro_NoQuedaNiLaNotaNiLaFila() => Escenario(nameof(EnvioPerdido_FallaElRastro_NoQuedaNiLaNotaNiLaFila));

        [TestMethod]
        public void EnvioPerdido_FallaElAsiento_NoQuedaNiLaNotaNiLaFila() => Escenario(nameof(EnvioPerdido_FallaElAsiento_NoQuedaNiLaNotaNiLaFila));

        [TestMethod]
        public void EnvioPerdido_YaRegistrado_409YNoSeCreaOtraNota() => Escenario(nameof(EnvioPerdido_YaRegistrado_409YNoSeCreaOtraNota));

        // «Ha vuelto» (17/12/26): la entrada de stock, «pendiente de ubicar», el contraasiento y la fila van juntos o no van
        [TestMethod]
        public void EnvioPerdidoHaVuelto_Bien_StockUbicacionContraasientoYFila() => Escenario(nameof(EnvioPerdidoHaVuelto_Bien_StockUbicacionContraasientoYFila));

        [TestMethod]
        public void EnvioPerdidoHaVuelto_FallaPrdExtrProducto_NoQuedaNada() => Escenario(nameof(EnvioPerdidoHaVuelto_FallaPrdExtrProducto_NoQuedaNada));

        [TestMethod]
        public void EnvioPerdidoHaVuelto_FallaElContraasiento_NoEntraElStock() => Escenario(nameof(EnvioPerdidoHaVuelto_FallaElContraasiento_NoEntraElStock));

        [TestMethod]
        public void EnvioPerdidoHaVuelto_YaAparecido_409SinTocarNada() => Escenario(nameof(EnvioPerdidoHaVuelto_YaAparecido_409SinTocarNada));

        // 29/12/26 (cliente 41035): «Quitar de mi listado» con dos contactos que se apuntan uno a otro como entrega por defecto
        [TestMethod]
        public void DejarDeVisitar_ContactosQueSeApuntanUnoAOtro_SeGuardanTodos() => Escenario(nameof(DejarDeVisitar_ContactosQueSeApuntanUnoAOtro_SeGuardanTodos));

        [TestMethod]
        public void DejarDeVisitar_FallaUnaFichaAMitad_NoQuedaNinguna() => Escenario(nameof(DejarDeVisitar_FallaUnaFichaAMitad_NoQuedaNinguna));

        // Sugerencia 1777 (28/12/26): cambiar la forma de pago y anular el enlace pendiente es todo o nada
        [TestMethod]
        public void Sugerencia1777_FormaPago_Bien_CambiaAnulaElEnlaceYDejaRastro() => Escenario(nameof(Sugerencia1777_FormaPago_Bien_CambiaAnulaElEnlaceYDejaRastro));

        [TestMethod]
        public void Sugerencia1777_FormaPago_FallaElRastro_ElEnlaceSiguePendiente() => Escenario(nameof(Sugerencia1777_FormaPago_FallaElRastro_ElEnlaceSiguePendiente));

        [TestMethod]
        public void Sugerencia1777_FormaPago_PagadoEntreMedias_409YNadaCambia() => Escenario(nameof(Sugerencia1777_FormaPago_PagadoEntreMedias_409YNadaCambia));

        [TestMethod]
        public void Sugerencia1777_FormaPago_CobradaEnCajasEntreMedias_409YNadaCambia() => Escenario(nameof(Sugerencia1777_FormaPago_CobradaEnCajasEntreMedias_409YNadaCambia));

        // Carlos 28/12/26: anular una ficha cuando deje de tener deuda (RepositorioAnulacionPendienteSql, por CambioClienteComercial)
        [TestMethod]
        public void AnulacionPendiente_Bien_AnulaCierraYDejaRastro() => Escenario(nameof(AnulacionPendiente_Bien_AnulaCierraYDejaRastro));

        [TestMethod]
        public void AnulacionPendiente_VuelveADeber_NoQuedaNada() => Escenario(nameof(AnulacionPendiente_VuelveADeber_NoQuedaNada));

        [TestMethod]
        public void AnulacionPendiente_FallaElRastro_NoQuedaNada() => Escenario(nameof(AnulacionPendiente_FallaElRastro_NoQuedaNada));

        [TestMethod]
        public void AnulacionPendiente_CanceladaEntreMedias_NoSeAnula() => Escenario(nameof(AnulacionPendiente_CanceladaEntreMedias_NoSeAnula));

        [TestMethod]
        public void AnulacionPendiente_PedirDosVeces_UnaSolaFila() => Escenario(nameof(AnulacionPendiente_PedirDosVeces_UnaSolaFila));

        [TestMethod]
        public void AnulacionPendiente_Listar_ConLaDeudaDeLaUnaYLaTres() => Escenario(nameof(AnulacionPendiente_Listar_ConLaDeudaDeLaUnaYLaTres));

        [TestMethod]
        public void SinEtiquetaPorAvisar_SeLeeAlTerminar_SinLoDescartado() => Escenario(nameof(SinEtiquetaPorAvisar_SeLeeAlTerminar_SinLoDescartado));

        [TestMethod]
        public void AnulacionPendiente_Avisadas_ElRastroDeLaEspera() => Escenario(nameof(AnulacionPendiente_Avisadas_ElRastroDeLaEspera));

        [TestMethod]
        public void AnulacionPendiente_AnuladaAMano_SeCierraSuPeticion() => Escenario(nameof(AnulacionPendiente_AnuladaAMano_SeCierraSuPeticion));

        [TestMethod]
        public void DiferenciaReposicion_LaVueltaQueYaEstaEnSusHuecos_NoSeUbica() => Escenario(nameof(DiferenciaReposicion_LaVueltaQueYaEstaEnSusHuecos_NoSeUbica));

        [TestMethod]
        public void DiferenciaReposicion_LaVueltaQueFaltaEnUbicaciones_QuedaPendienteDeUbicar() => Escenario(nameof(DiferenciaReposicion_LaVueltaQueFaltaEnUbicaciones_QuedaPendienteDeUbicar));

        [TestMethod]
        public void CompletarDatosFiscales_Bien_QuedaConNombreYRastroAntesDeEnviarla() => Escenario(nameof(CompletarDatosFiscales_Bien_QuedaConNombreYRastroAntesDeEnviarla));

        [TestMethod]
        public void CompletarDatosFiscales_FallaElRastro_LaFacturaSigueIgualYNoSeEnvia() => Escenario(nameof(CompletarDatosFiscales_FallaElRastro_LaFacturaSigueIgualYNoSeEnvia));

        [TestMethod]
        public void CodigosMaestros_CentrosCosteYDepartamentos_ConLoQueRellenanYDeQueDependen() => Escenario(nameof(CodigosMaestros_CentrosCosteYDepartamentos_ConLoQueRellenanYDeQueDependen));

        [TestMethod]
        public void MedicionDeConsultas_LaMuestraYLasDelPickingValen() => Escenario(nameof(MedicionDeConsultas_LaMuestraYLasDelPickingValen));

        [TestMethod]
        public void SeriesCambioDeAnio_ComoElUpdateDeSiempre_IdempotenteYSinBajar() => Escenario(nameof(SeriesCambioDeAnio_ComoElUpdateDeSiempre_IdempotenteYSinBajar));

        [TestMethod]
        public void SeriesCambioDeAnio_FallaElRastro_NoCambiaNinguna() => Escenario(nameof(SeriesCambioDeAnio_FallaElRastro_NoCambiaNinguna));

        [TestMethod]
        public void CodigosMaestros_LosDemasCampos_SusConsultasValen() => Escenario(nameof(CodigosMaestros_LosDemasCampos_SusConsultasValen));

        [TestMethod]
        public void DiferenciaReposicion_HastaConfirmarNadieMueveEseProducto() => Escenario(nameof(DiferenciaReposicion_HastaConfirmarNadieMueveEseProducto));

        [TestMethod]
        public void DiferenciaReposicion_SinTransaccion_NoSeMueveNada() => Escenario(nameof(DiferenciaReposicion_SinTransaccion_NoSeMueveNada));

        [TestMethod]
        public void EsquemaDesdeSsdl_TiposNulosClaveEIdentidad()
        {
            XDocument ssdl = EsquemaDesdeSsdl.Leer();
            string modificaciones = EsquemaDesdeSsdl.CrearTabla(ssdl, "Modificaciones");
            StringAssert.Contains(modificaciones, "CREATE TABLE [dbo].[Modificaciones]");
            StringAssert.Contains(modificaciones, "[id] int IDENTITY(1,1) NOT NULL");
            StringAssert.Contains(modificaciones, "[Anterior] nvarchar(max) NULL");
            StringAssert.Contains(modificaciones, "[Tabla] nvarchar(50) NULL");
            StringAssert.Contains(modificaciones, "[Fecha] datetime NOT NULL DEFAULT (GETDATE())");
            StringAssert.Contains(modificaciones, "PRIMARY KEY ([id])");
            StringAssert.Contains(EsquemaDesdeSsdl.CrearTabla(ssdl, "CCC"), "PRIMARY KEY ([Empresa], [Cliente], [Contacto], [Número])");
        }
    }

    /// <summary>Incidencia 1629 (capa 2): las postcondiciones puras de los caminos migrados (sin base de datos).</summary>
    [TestClass]
    public class ReglasPostcondicionCaminosTests
    {
        [TestMethod]
        public void ContactoDefecto_TodasConElNuevo_SinMotivo()
        {
            Assert.IsNull(ReglaContactoDefecto.MotivoNoQuedoEscrito(new string[0], "1"));
            Assert.IsNull(ReglaContactoDefecto.MotivoNoQuedoEscrito(null, "1"));
        }

        [TestMethod]
        public void ContactoDefecto_FichasSinElNuevo_MotivoDeUstedConLasFichas()
        {
            Assert.AreEqual("la entrega por defecto no ha quedado en el contacto 1 en las fichas 0, 2. Vuelva a intentarlo y, si se repite, avise a Informática.",
                ReglaContactoDefecto.MotivoNoQuedoEscrito(new[] { "0  ", "2", "0" }, "1  "));
        }

        [TestMethod]
        public void DireccionFacturacion_SoloLaElegida_SinMotivo()
        {
            Assert.IsNull(ReglaDireccionFacturacion.MotivoPrincipalesAlGuardar(new[] { "1  " }, "42143", "1"));
        }

        [TestMethod]
        public void DireccionFacturacion_NingunaOVarias_Motivo()
        {
            StringAssert.Contains(ReglaDireccionFacturacion.MotivoPrincipalesAlGuardar(new string[0], "42143", "1"), "se quedaría con ningún contacto");
            StringAssert.Contains(ReglaDireccionFacturacion.MotivoPrincipalesAlGuardar(new[] { "1", "2" }, "42143", "1"),
                "se quedaría con los contactos 1, 2 como dirección de facturación en vez de solo el 1");
            StringAssert.Contains(ReglaDireccionFacturacion.MotivoPrincipalesAlGuardar(new[] { "2" }, "42143", "1"), "con el contacto 2");
        }

        [TestMethod]
        public void PropagarNif_SinPendientes_SinMotivo_YConPendientes_LosNombra()
        {
            Assert.IsNull(ReglaDireccionFacturacion.MotivoSiguenSinNif(new string[0]));
            Assert.AreEqual("el contacto 2 sigue sin NIF. Recargue y vuelva a intentarlo.", ReglaDireccionFacturacion.MotivoSiguenSinNif(new[] { "2  " }));
            StringAssert.StartsWith(ReglaDireccionFacturacion.MotivoSiguenSinNif(new[] { "1", "2" }), "los contactos 1, 2 siguen sin NIF");
        }

        [TestMethod]
        public void CopiaPrincipal_CuentasYAsignadaEnSuSitio_SinMotivo()
        {
            var r = new ResultadoCopiaDatosPrincipal { CccAsignado = "1" };
            r.NuevosCccs.Add(new CCC { Número = "1  " });
            Assert.IsNull(ServicioGestorClientes.MotivoCopiaNoQuedoEscrita(r, "1  ", new[] { "1" }));
            Assert.IsNull(ServicioGestorClientes.MotivoCopiaNoQuedoEscrita(new ResultadoCopiaDatosPrincipal(), null, new string[0]), "Nada que copiar");
        }

        [TestMethod]
        public void CopiaPrincipal_FaltaUnaCuentaOLaAsignada_Motivo()
        {
            var r = new ResultadoCopiaDatosPrincipal { CccAsignado = "1" };
            r.NuevosCccs.Add(new CCC { Número = "1" });
            Assert.AreEqual("no han quedado las cuentas 1 en el contacto. Vuelva a intentarlo.", ServicioGestorClientes.MotivoCopiaNoQuedoEscrita(r, "1", new string[0]));
            Assert.AreEqual("el contacto no ha quedado con la cuenta 1. Vuelva a intentarlo.", ServicioGestorClientes.MotivoCopiaNoQuedoEscrita(r, null, new[] { "1" }));
        }
    }

    /// <summary>
    /// Incidencia 1629 (capa 2): el CREATE TABLE de una tabla del EDMX a partir de su SSDL (el recurso que compila NestoAPI), para probar caminos
    /// con el NVEntities de verdad contra LocalDB. Columnas, tipos, nulos, identidad y clave primaria; las NOT NULL llevan un DEFAULT neutro para
    /// que las filas de prueba solo tengan que dar lo que importa. Sin claves ajenas ni disparadores.
    /// </summary>
    internal static class EsquemaDesdeSsdl
    {
        private const string RECURSO = "Models.NestoEntities.ssdl";

        public static XDocument Leer()
        {
            using (Stream flujo = typeof(NVEntities).Assembly.GetManifestResourceStream(RECURSO))
            {
                if (flujo == null)
                {
                    throw new InvalidOperationException($"No está el recurso {RECURSO} en NestoAPI.dll.");
                }
                return XDocument.Load(flujo);
            }
        }

        public static string CrearTabla(XDocument ssdl, string conjunto)
        {
            XNamespace ns = ssdl.Root.Name.Namespace;
            XElement contenedor = ssdl.Root.Element(ns + "EntityContainer");
            XElement set = contenedor.Elements(ns + "EntitySet").Single(e => (string)e.Attribute("Name") == conjunto);
            string tipo = ((string)set.Attribute("EntityType")).Split('.').Last();
            string esquema = (string)set.Attribute("Schema") ?? "dbo";
            string tabla = (string)set.Attribute("Table") ?? conjunto;
            XElement entidad = ssdl.Root.Elements(ns + "EntityType").Single(e => (string)e.Attribute("Name") == tipo);

            var columnas = new List<string>();
            foreach (XElement p in entidad.Elements(ns + "Property"))
            {
                columnas.Add(Columna(p));
            }
            List<string> clave = entidad.Element(ns + "Key").Elements(ns + "PropertyRef").Select(r => $"[{(string)r.Attribute("Name")}]").ToList();
            var sql = new StringBuilder();
            _ = sql.Append($"CREATE TABLE [{esquema}].[{tabla}] (").Append(string.Join(", ", columnas));
            _ = sql.Append($", CONSTRAINT [PK_{tabla}] PRIMARY KEY ({string.Join(", ", clave)}))");
            return sql.ToString();
        }

        private static string Columna(XElement p)
        {
            string nombre = (string)p.Attribute("Name");
            string tipo = ((string)p.Attribute("Type")).ToLowerInvariant();
            string max = (string)p.Attribute("MaxLength");
            string precision = (string)p.Attribute("Precision");
            string escala = (string)p.Attribute("Scale");
            bool nulo = (string)p.Attribute("Nullable") != "false";
            string generado = (string)p.Attribute("StoreGeneratedPattern");

            string sqlTipo;
            if (tipo.Contains("("))
            {
                sqlTipo = tipo;
            }
            else if (tipo == "timestamp" || tipo == "rowversion")
            {
                return $"[{nombre}] rowversion NOT NULL";
            }
            else if (new[] { "char", "nchar", "varchar", "nvarchar", "binary", "varbinary" }.Contains(tipo))
            {
                string largo = string.IsNullOrEmpty(max) || max.Equals("max", StringComparison.OrdinalIgnoreCase)
                    ? (tipo.StartsWith("var", StringComparison.Ordinal) || tipo.StartsWith("nvar", StringComparison.Ordinal) ? "max" : "1")
                    : max;
                sqlTipo = $"{tipo}({largo})";
            }
            else if (tipo == "decimal" || tipo == "numeric")
            {
                sqlTipo = $"{tipo}({precision ?? "18"},{escala ?? "0"})";
            }
            else if ((tipo == "datetime2" || tipo == "time" || tipo == "datetimeoffset") && precision != null)
            {
                sqlTipo = $"{tipo}({precision})";
            }
            else
            {
                sqlTipo = tipo;
            }

            if (generado == "Identity")
            {
                return $"[{nombre}] {sqlTipo} IDENTITY(1,1) NOT NULL";
            }
            return nulo ? $"[{nombre}] {sqlTipo} NULL" : $"[{nombre}] {sqlTipo} NOT NULL DEFAULT ({PorDefecto(sqlTipo)})";
        }

        private static string PorDefecto(string sqlTipo)
        {
            string t = sqlTipo.Split('(')[0];
            switch (t)
            {
                case "char":
                case "nchar":
                case "varchar":
                case "nvarchar":
                case "text":
                case "ntext":
                    return "''";
                case "date":
                case "datetime":
                case "datetime2":
                case "smalldatetime":
                case "datetimeoffset":
                    return "GETDATE()";
                case "time":
                    return "'00:00'";
                case "uniqueidentifier":
                    return "NEWID()";
                case "binary":
                case "varbinary":
                    return "0x";
                default:
                    return "0";
            }
        }
    }

    /// <summary>Lo que corre dentro del AppDomain aparte: el NVEntities de verdad contra la base de prueba y los caminos migrados.</summary>
    public sealed class EjecutorCaminosTodoONadaLocalDb : MarshalByRefObject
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
        private const string CLIENTE = "42143";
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
            EventosPromesaRiesgo.LeerModo = () => ModoAvisoPromesaRiesgo.Apagado;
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
                Limpiar();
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

        // ---- utilidades (todas leen o escriben por OTRA conexión: lo confirmado) ----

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

        private void Limpiar()
        {
            foreach (string tabla in CaminosTodoONadaLocalDbTests.TABLAS.Concat(new[] { "Almacenes", "FallosProvocados", "EnviosAgenciaPerdidos", "AsientosPrueba", "ClientesAnulacionPendiente",
                "Delegaciones", "Departamentos", "TiposRuta", "TiposApunte", "Diarios", "Series" }))
            {
                Sql($"DELETE FROM dbo.[{tabla}]");
            }
        }

        private void Fallar(string que) => Sql("INSERT INTO dbo.FallosProvocados (Que) VALUES (@p0)", que);

        private void Ficha(string contacto, bool principal, string contactoDefecto = null, string nif = null, short estado = 0, string ccc = null) =>
            Sql("INSERT INTO dbo.Clientes (Empresa, [Nº Cliente], Contacto, ClientePrincipal, ContactoDefecto, [CIF/NIF], Estado, CCC, Nombre, Usuario) " +
                "VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, 'PELUQUERIA', 'prueba')",
                EMPRESA, CLIENTE, contacto, principal, contactoDefecto ?? contacto, nif, estado, ccc);

        private string ContactoDefectoDe(string contacto) =>
            ((string)Valor("SELECT ContactoDefecto FROM dbo.Clientes WHERE Empresa = @p0 AND [Nº Cliente] = @p1 AND Contacto = @p2", EMPRESA, CLIENTE, contacto))?.Trim();

        private List<string> Principales()
        {
            var lista = new List<string>();
            using (var conexion = new SqlConnection(cadena))
            using (var comando = new SqlCommand("SELECT RTRIM(Contacto) FROM dbo.Clientes WHERE ClientePrincipal = 1 ORDER BY Contacto", conexion))
            {
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        lista.Add(r.GetString(0));
                    }
                }
            }
            return lista;
        }

        private int Rastros(string tabla) => Contar("SELECT COUNT(*) FROM dbo.Modificaciones WHERE Tabla = @p0", tabla);

        private void UnaRegistradaQueEmpieza(string inicio)
        {
            Assert.AreEqual(1, registradas.Count, "Una entrada en ELMAH: " + string.Join(" | ", registradas.Select(e => e.Message)));
            StringAssert.StartsWith(registradas[0].Message, inicio);
        }

        // ---- Sugerencia 1777: forma de pago de una inscripción ----

        /// <summary>Una inscripción reservada con tarjeta y su enlace pendiente. Devuelve el Id de la inscripción.</summary>
        private int InscripcionConEnlace()
        {
            Sql("INSERT INTO dbo.Eventos (Empresa, Titulo, Fecha, ImporteSenal, ImporteSenalNoReembolsable, Activo, Usuario, FechaModificacion) " +
                "VALUES ('1', 'Masterclass', DATEADD(day, 20, GETDATE()), 120, 0, 1, 'prueba', GETDATE())");
            Sql("INSERT INTO dbo.PagosTPV (NumeroOrden, Tipo, Empresa, Cliente, Importe, Estado, FechaCreacion, Usuario, TokenAcceso) " +
                "VALUES ('A1B2C3D4E5F6', 'TPVVirtual', '1', @p0, 120, 'Pendiente', GETDATE(), 'prueba', NEWID())", CLIENTE);
            Sql("INSERT INTO dbo.EventosInscripciones (EventoId, Empresa, Cliente, Contacto, Origen, Estado, PagoTPVId, FormaPago, Modalidad, UsuarioCreacion, " +
                "FechaCreacion, Usuario, FechaModificacion) SELECT (SELECT MAX(Id) FROM dbo.Eventos), '1', @p0, '0', 'Nesto', 'Reservada', " +
                "(SELECT MAX(Id) FROM dbo.PagosTPV), 'Tarjeta', 'Reembolsable', 'prueba', GETDATE(), 'prueba', GETDATE()", CLIENTE);
            return Contar("SELECT MAX(Id) FROM dbo.EventosInscripciones");
        }

        private static readonly System.Security.Principal.IPrincipal VENDEDOR_PRUEBA =
            new System.Security.Principal.GenericPrincipal(new System.Security.Principal.GenericIdentity("NUEVAVISION\\Lidia"), new string[0]);

        /// <summary>El servicio con la transacción, el UPDATE de los enlaces y el bloqueo de verdad.</summary>
        private async Task<NestoAPI.Infraestructure.Eventos.InscripcionEventoDTO> PasarATransferencia(int id,
            Action<NestoAPI.Infraestructure.Eventos.ServicioInscripcionesEventos> preparar = null)
        {
            using (NVEntities db = Contexto())
            {
                var servicio = new NestoAPI.Infraestructure.Eventos.ServicioInscripcionesEventos(db, () => DateTime.Now, null);
                preparar?.Invoke(servicio);
                return await servicio.CambiarFormaPago(id, new NestoAPI.Infraestructure.Eventos.CambiarFormaPagoInscripcionDTO { FormaPago = "Transferencia" },
                    VENDEDOR_PRUEBA).ConfigureAwait(false);
            }
        }

        private void NadaHaCambiado(string estadoEnlace)
        {
            Assert.AreEqual("Tarjeta", Valor("SELECT FormaPago FROM dbo.EventosInscripciones"));
            Assert.AreEqual(estadoEnlace, Valor("SELECT Estado FROM dbo.PagosTPV"));
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.Modificaciones"));
        }

        private async Task Sugerencia1777_FormaPago_Bien_CambiaAnulaElEnlaceYDejaRastro()
        {
            int id = InscripcionConEnlace();
            _ = await PasarATransferencia(id).ConfigureAwait(false);
            Assert.AreEqual("Transferencia", Valor("SELECT FormaPago FROM dbo.EventosInscripciones"));
            Assert.AreEqual("Cancelado", Valor("SELECT Estado FROM dbo.PagosTPV"));
            Assert.AreEqual("NUEVAVISION\\Lidia", Valor("SELECT Usuario FROM dbo.Modificaciones WHERE Tabla = 'PagosTPV'"), "el usuario real, no la cuenta del servidor");
            Assert.AreEqual(id + ": Tarjeta", Valor("SELECT Anterior FROM dbo.Modificaciones WHERE Tabla = 'InscripcionFormaPago'"));
            Assert.AreEqual("NUEVAVISION\\Lidia", Valor("SELECT Usuario FROM dbo.Modificaciones WHERE Tabla = 'InscripcionFormaPago'"));
        }

        private async Task Sugerencia1777_FormaPago_FallaElRastro_ElEnlaceSiguePendiente()
        {
            int id = InscripcionConEnlace();
            Fallar("Modificaciones");
            bool fallo = false;
            try
            {
                _ = await PasarATransferencia(id).ConfigureAwait(false);
            }
            catch (Exception)
            {
                fallo = true;
            }
            Assert.IsTrue(fallo);
            NadaHaCambiado("Pendiente");
        }

        private async Task Sugerencia1777_FormaPago_PagadoEntreMedias_409YNadaCambia()
        {
            int id = InscripcionConEnlace();
            NestoAPI.Infraestructure.Exceptions.NestoBusinessException error = null;
            try
            {
                _ = await PasarATransferencia(id, servicio =>
                {
                    Func<string, List<int>, Task<List<int>>> deVerdad = servicio.AnularEnlacesPago;
                    servicio.AnularEnlacesPago = (empresa, ids) =>
                    {
                        Sql("UPDATE dbo.PagosTPV SET Estado = 'Autorizado'"); // Redsys, por otra conexión
                        return deVerdad(empresa, ids);
                    };
                }).ConfigureAwait(false);
            }
            catch (NestoAPI.Infraestructure.Exceptions.NestoBusinessException ex)
            {
                error = ex;
            }
            Assert.AreEqual("ENLACE_PAGO_PAGADO", error?.Context?.ErrorCode);
            NadaHaCambiado("Autorizado");
        }

        private async Task Sugerencia1777_FormaPago_CobradaEnCajasEntreMedias_409YNadaCambia()
        {
            int id = InscripcionConEnlace();
            NestoAPI.Infraestructure.Exceptions.NestoBusinessException error = null;
            try
            {
                _ = await PasarATransferencia(id, servicio =>
                {
                    Func<int, Task<string>> deVerdad = servicio.LeerEstadoBloqueando;
                    servicio.LeerEstadoBloqueando = i =>
                    {
                        Sql("UPDATE dbo.EventosInscripciones SET Estado = 'Pagada'");
                        return deVerdad(i);
                    };
                }).ConfigureAwait(false);
            }
            catch (NestoAPI.Infraestructure.Exceptions.NestoBusinessException ex)
            {
                error = ex;
            }
            Assert.AreEqual("INSCRIPCION_YA_PAGADA", error?.Context?.ErrorCode);
            NadaHaCambiado("Pendiente");
        }

        // ---- Anular una ficha cuando deje de tener deuda ----

        private RepositorioAnulacionPendienteSql RepositorioAnulacion() => new RepositorioAnulacionPendienteSql { CrearContexto = Contexto };

        private async Task<AnulacionPendienteFila> FichaPedida()
        {
            Ficha("0", principal: true);
            Sql("UPDATE dbo.Clientes SET Vendedor = 'JE'");
            Sql("INSERT INTO dbo.VendedoresClienteGrupoProducto (Empresa, Cliente, Contacto, GrupoProducto, Vendedor, Estado) VALUES (@p0, @p1, '0', 'PEL', 'JE', 0)", EMPRESA, CLIENTE);
            Assert.IsTrue(await RepositorioAnulacion().Crear(new AnulacionPendienteFila
            {
                Empresa = EMPRESA, Cliente = CLIENTE, Contacto = "0", Usuario = "NUEVAVISION\\Laura", Comentario = "ahora es otra ficha"
            }).ConfigureAwait(false));
            return (await RepositorioAnulacion().LeerPendientes().ConfigureAwait(false)).Single();
        }

        private void Apunte(string empresa, decimal pendiente) =>
            Sql("INSERT INTO dbo.ExtractoCliente (Empresa, [Número], Contacto, ImportePdte) VALUES (@p0, @p1, '0', @p2)", empresa, CLIENTE, pendiente);

        private void SigueActivaYPendiente()
        {
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Clientes WHERE Estado = 0 AND Vendedor = 'JE'"));
            Assert.AreEqual("Pendiente", Valor("SELECT Estado FROM dbo.ClientesAnulacionPendiente"));
            Assert.AreEqual(0, Rastros(ReglaAnulacionPendiente.TABLA_RASTRO));
        }

        private async Task AnulacionPendiente_Bien_AnulaCierraYDejaRastro()
        {
            AnulacionPendienteFila fila = await FichaPedida().ConfigureAwait(false);
            Apunte("4", 14m); // la 4 no es deuda
            string estadoAlAvisar = null;

            Assert.IsTrue(await RepositorioAnulacion().Anular(fila, () =>
            {
                estadoAlAvisar = (string)Valor("SELECT Estado FROM dbo.ClientesAnulacionPendiente"); // otra conexión: ya confirmado
                return Task.CompletedTask;
            }).ConfigureAwait(false));

            Assert.AreEqual("Anulado", estadoAlAvisar);
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Clientes WHERE Estado = -1 AND Vendedor = 'NV' AND Usuario = 'NUEVAVISION\\Laura'"), "el usuario que la pidió");
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.VendedoresClienteGrupoProducto WHERE Vendedor = 'NV'"));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Modificaciones WHERE Tabla = 'ClienteAnulacionPendiente' AND Usuario = 'NUEVAVISION\\Laura' AND Anterior LIKE '%estado 0, vendedor JE' AND Nuevo LIKE 'estado -1, vendedor NV%'"));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.ClientesAnulacionPendiente WHERE UsuarioResolucion = @p0 AND FechaResolucion IS NOT NULL", ReglaAnulacionPendiente.USUARIO_SISTEMA));
            Assert.AreEqual(0, registradas.Count);
        }

        private async Task AnulacionPendiente_VuelveADeber_NoQuedaNada()
        {
            AnulacionPendienteFila fila = await FichaPedida().ConfigureAwait(false);
            Apunte("3", 25m);
            _ = await Assert.ThrowsExceptionAsync<ClienteNoAnulableException>(() => RepositorioAnulacion().Anular(fila, null)).ConfigureAwait(false);
            SigueActivaYPendiente();
        }

        private async Task AnulacionPendiente_FallaElRastro_NoQuedaNada()
        {
            AnulacionPendienteFila fila = await FichaPedida().ConfigureAwait(false);
            Fallar("Modificaciones");
            bool avisado = false;
            _ = await Assert.ThrowsExceptionAsync<SqlException>(() => RepositorioAnulacion().Anular(fila, () => { avisado = true; return Task.CompletedTask; })).ConfigureAwait(false);
            Assert.IsFalse(avisado);
            SigueActivaYPendiente();
        }

        private async Task AnulacionPendiente_CanceladaEntreMedias_NoSeAnula()
        {
            AnulacionPendienteFila fila = await FichaPedida().ConfigureAwait(false);
            Assert.IsTrue(await RepositorioAnulacion().Cerrar(fila.Id, "Cancelada", "NUEVAVISION\\Laura", null).ConfigureAwait(false));
            Assert.IsFalse(await RepositorioAnulacion().Cerrar(fila.Id, "Cancelada", "NUEVAVISION\\Laura", null).ConfigureAwait(false));
            Assert.IsFalse(await RepositorioAnulacion().Anular(fila, null).ConfigureAwait(false));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Clientes WHERE Estado = 0 AND Vendedor = 'JE'"));
            Assert.AreEqual("Cancelada", Valor("SELECT Estado FROM dbo.ClientesAnulacionPendiente"));
        }

        private async Task AnulacionPendiente_PedirDosVeces_UnaSolaFila()
        {
            AnulacionPendienteFila fila = await FichaPedida().ConfigureAwait(false);
            Assert.AreEqual(CLIENTE, fila.Cliente, "sin el relleno del char");
            Assert.IsFalse(await RepositorioAnulacion().Crear(fila).ConfigureAwait(false));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.ClientesAnulacionPendiente"));
            Assert.AreEqual(fila.Id, (await RepositorioAnulacion().LeerPendiente(EMPRESA, CLIENTE, "0").ConfigureAwait(false)).Id);
            // cancelada, se puede volver a pedir
            _ = await RepositorioAnulacion().Cerrar(fila.Id, "Cancelada", "x", null).ConfigureAwait(false);
            Assert.IsTrue(await RepositorioAnulacion().Crear(fila).ConfigureAwait(false));
        }

        private async Task AnulacionPendiente_Listar_ConLaDeudaDeLaUnaYLaTres()
        {
            _ = await FichaPedida().ConfigureAwait(false);
            Apunte("1", 10m);
            Apunte("3", 25.5m);
            Apunte("4", 99m);
            Apunte("1", 0m);
            Sql("INSERT INTO dbo.LinPedidoVta (Empresa, [Número], [Nº Cliente], Estado) VALUES (@p0, 900001, @p1, -1), (@p0, 900001, @p1, 1), (@p0, 900002, @p1, 2)", EMPRESA, CLIENTE);

            AnulacionPendienteDTO a = (await RepositorioAnulacion().Listar(null, null, null).ConfigureAwait(false)).Single();
            Assert.AreEqual("PELUQUERIA", a.Nombre);
            Assert.AreEqual((short?)0, a.EstadoCliente);
            Assert.AreEqual("JE", a.Vendedor);
            Assert.AreEqual("JE", a.VendedorPeluqueria);
            Assert.AreEqual(35.5m, a.Deuda);
            Assert.AreEqual(2, a.ApuntesPendientes);
            Assert.AreEqual(1, a.PedidosSinServir);
            Assert.AreEqual(1, (await RepositorioAnulacion().Listar(EMPRESA, CLIENTE, "0").ConfigureAwait(false)).Count);
            Assert.AreEqual(0, (await RepositorioAnulacion().Listar(EMPRESA, CLIENTE, "1").ConfigureAwait(false)).Count);
        }

        private async Task SinEtiquetaPorAvisar_SeLeeAlTerminar_SinLoDescartado()
        {
            var repositorio = new NestoAPI.Infraestructure.PreparacionAlmacen.RepositorioSinEtiquetaPorAvisarSql { CrearContexto = Contexto };
            Guid descartada = Guid.NewGuid(), buena = Guid.NewGuid();
            async Task Apuntar(string almacen, int traspaso, string producto, Guid? id) => await repositorio.Apuntar("1  ", almacen, traspaso,
                new NestoAPI.Infraestructure.PreparacionAlmacen.ApunteSinEtiqueta { Producto = producto, Unidades = 2, IdRecepcion = id }).ConfigureAwait(false);
            async Task<string> Leer() => string.Join(",", (await repositorio.Leer("1", "REI", 100).ConfigureAwait(false)).Select(a => a.Producto).OrderBy(p => p));
            await Apuntar("rei", 100, "A", buena).ConfigureAwait(false);
            await Apuntar("REI", 100, "B", descartada).ConfigureAwait(false);
            await Apuntar("REI", 100, "C", null).ConfigureAwait(false);
            await Apuntar("REI", 101, "D", buena).ConfigureAwait(false);
            await Apuntar("ALC", 100, "E", buena).ConfigureAwait(false);

            Assert.AreEqual("A,B,C", await Leer().ConfigureAwait(false), "sin la tabla de lo leído en curso, todos los de la reposición");

            Sql("CREATE TABLE dbo.RecepcionesLecturasEnCurso (Empresa char(3), TipoOrigen char(4), Documento varchar(20), Almacen char(3), IdRecepcion uniqueidentifier, Estado varchar(12))");
            try
            {
                Sql($"INSERT INTO dbo.RecepcionesLecturasEnCurso VALUES ('1', 'REPO', '100', 'REI', '{descartada}', 'Descartada'), ('1', 'REPO', '100', 'REI', '{buena}', 'Terminada')");
                Assert.AreEqual("A,C", await Leer().ConfigureAwait(false));
            }
            finally
            {
                Sql("DROP TABLE dbo.RecepcionesLecturasEnCurso");
            }
        }

        private async Task AnulacionPendiente_Avisadas_ElRastroDeLaEspera()
        {
            AnulacionPendienteFila fila = await FichaPedida().ConfigureAwait(false);
            Assert.AreEqual(0, (await RepositorioAnulacion().AvisadasDesde(DateTime.Today).ConfigureAwait(false)).Count);
            await RepositorioAnulacion().MarcarAvisadas(new[] { fila }).ConfigureAwait(false);
            Assert.AreEqual(fila.Id, (await RepositorioAnulacion().AvisadasDesde(DateTime.Today).ConfigureAwait(false)).Single());
            Assert.AreEqual(0, (await RepositorioAnulacion().AvisadasDesde(DateTime.Today.AddDays(1)).ConfigureAwait(false)).Count);
        }

        private async Task AnulacionPendiente_AnuladaAMano_SeCierraSuPeticion()
        {
            _ = await FichaPedida().ConfigureAwait(false);
            using (NVEntities db = Contexto())
            {
                Cliente ficha = db.Clientes.Single();
                RepositorioAnulacionPendienteSql.CerrarPorAnulacionAMano(db, ficha, "NUEVAVISION\\Otra");
                Assert.AreEqual("Pendiente", Valor("SELECT Estado FROM dbo.ClientesAnulacionPendiente"), "la ficha está activa: no se cierra");
                ficha.Estado = -1;
                RepositorioAnulacionPendienteSql.CerrarPorAnulacionAMano(db, ficha, "NUEVAVISION\\Otra");
            }
            Assert.AreEqual("Anulado", Valor("SELECT Estado FROM dbo.ClientesAnulacionPendiente"));
            Assert.AreEqual("NUEVAVISION\\Otra", Valor("SELECT UsuarioResolucion FROM dbo.ClientesAnulacionPendiente"));
        }

        // ---- Entrega por defecto ----

        private RepositorioContactoDefecto RepositorioContactoDefecto() => new RepositorioContactoDefecto { CrearContexto = Contexto };

        private async Task ContactoDefecto_Bien_GuardaLaFichaYElRastro()
        {
            Ficha("0", principal: true, contactoDefecto: "0");
            Ficha("1", principal: false);

            await RepositorioContactoDefecto().Guardar(EMPRESA, CLIENTE, new[] { "0" }, "0", "1", "NUEVAVISION\\Carlos").ConfigureAwait(false);

            Assert.AreEqual("1", ContactoDefectoDe("0"));
            Assert.AreEqual(1, Rastros(NestoAPI.Infraestructure.Clientes.RepositorioContactoDefecto.TABLA_MODIFICACIONES));
            Assert.AreEqual(0, registradas.Count);
        }

        private async Task ContactoDefecto_FallaElRastro_NoQuedaNada()
        {
            Ficha("0", principal: true, contactoDefecto: "0");
            Ficha("1", principal: false);
            Fallar("Modificaciones");

            _ = await Assert.ThrowsExceptionAsync<SqlException>(() =>
                RepositorioContactoDefecto().Guardar(EMPRESA, CLIENTE, new[] { "0" }, "0", "1", "NUEVAVISION\\Carlos")).ConfigureAwait(false);

            Assert.AreEqual("0", ContactoDefectoDe("0"), "El UPDATE de la ficha se ha deshecho");
            Assert.AreEqual(0, Rastros(NestoAPI.Infraestructure.Clientes.RepositorioContactoDefecto.TABLA_MODIFICACIONES));
            UnaRegistradaQueEmpieza("[Todo o nada] Entrega por defecto del cliente 42143 deshecho: Fallo provocado al apuntar el rastro");
        }

        private async Task ContactoDefecto_NoQuedaEscrito_LaPostcondicionDeshace()
        {
            Ficha("0", principal: true, contactoDefecto: "0");
            Ficha("1", principal: false);
            Fallar("Clientes revierte");

            PostcondicionIncumplidaException ex = await Assert.ThrowsExceptionAsync<PostcondicionIncumplidaException>(() =>
                RepositorioContactoDefecto().Guardar(EMPRESA, CLIENTE, new[] { "0" }, "0", "1", "NUEVAVISION\\Carlos")).ConfigureAwait(false);

            StringAssert.Contains(ex.Message, "la entrega por defecto no ha quedado en el contacto 1 en la ficha 0");
            Assert.AreEqual(0, Rastros(NestoAPI.Infraestructure.Clientes.RepositorioContactoDefecto.TABLA_MODIFICACIONES), "Tampoco queda el rastro");
            Assert.AreEqual(1, registradas.Count);
        }

        // ---- Dirección de facturación ----

        private RepositorioDireccionFacturacion RepositorioDireccion() => new RepositorioDireccionFacturacion { CrearContexto = Contexto };

        private async Task DireccionFacturacion_Bien_CambiaLaPrincipalConSuEntregaYRastro()
        {
            Ficha("0", principal: true, contactoDefecto: "2");
            Ficha("1", principal: false);
            Ficha("2", principal: false);

            await RepositorioDireccion().Guardar(EMPRESA, CLIENTE, new[] { "0" }, "1", "2", "NUEVAVISION\\Carlos", "antes", "después").ConfigureAwait(false);

            CollectionAssert.AreEqual(new[] { "1" }, Principales());
            Assert.AreEqual("2", ContactoDefectoDe("1"), "La entrega por defecto se copia a la nueva");
            Assert.AreEqual(1, Rastros(ReglaDireccionFacturacion.TABLA_MODIFICACIONES));
            Assert.AreEqual(0, registradas.Count);
        }

        private async Task DireccionFacturacion_FallaElRastro_LaPrincipalSigueSiendoLaDeAntes()
        {
            Ficha("0", principal: true);
            Ficha("1", principal: false);
            Fallar("Modificaciones");

            _ = await Assert.ThrowsExceptionAsync<SqlException>(() =>
                RepositorioDireccion().Guardar(EMPRESA, CLIENTE, new[] { "0" }, "1", null, "NUEVAVISION\\Carlos", "antes", "después")).ConfigureAwait(false);

            CollectionAssert.AreEqual(new[] { "0" }, Principales(), "Ni se quita la de antes ni se pone la nueva");
            Assert.AreEqual(0, Rastros(ReglaDireccionFacturacion.TABLA_MODIFICACIONES));
            UnaRegistradaQueEmpieza("[Todo o nada] Dirección de facturación del cliente 42143 deshecho: Fallo provocado al apuntar el rastro");
        }

        private async Task DireccionFacturacion_ContactoQueYaNoExiste_ElMismo409YNoSeQuitaNada()
        {
            Ficha("0", principal: true);

            InvalidOperationException ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                RepositorioDireccion().Guardar(EMPRESA, CLIENTE, new[] { "0" }, "9", null, "NUEVAVISION\\Carlos", "antes", "después")).ConfigureAwait(false);

            Assert.AreEqual("El contacto 9 del cliente 42143 ya no existe. Recargue y vuelva a intentarlo.", ex.Message, "El mismo mensaje que antes");
            CollectionAssert.AreEqual(new[] { "0" }, Principales());
            Assert.AreEqual(0, Rastros(ReglaDireccionFacturacion.TABLA_MODIFICACIONES));
        }

        private async Task DireccionFacturacion_OtraPrincipalALaVez_LaPostcondicionDeshace()
        {
            // Se leyó con solo la 0 como principal; mientras, alguien marcó también la 2 (no está en «quitar»)
            Ficha("0", principal: true);
            Ficha("1", principal: false);
            Ficha("2", principal: true);

            PostcondicionIncumplidaException ex = await Assert.ThrowsExceptionAsync<PostcondicionIncumplidaException>(() =>
                RepositorioDireccion().Guardar(EMPRESA, CLIENTE, new[] { "0" }, "1", null, "NUEVAVISION\\Carlos", "antes", "después")).ConfigureAwait(false);

            Assert.IsInstanceOfType(ex, typeof(InvalidOperationException), "Para que ServicioDireccionFacturacion lo convierta en el 409 CLIENTE_CAMBIADO de siempre");
            StringAssert.Contains(ex.Message, "se quedaría con los contactos 1, 2 como dirección de facturación en vez de solo el 1");
            CollectionAssert.AreEqual(new[] { "0", "2" }, Principales(), "Como estaba");
            Assert.AreEqual(0, Rastros(ReglaDireccionFacturacion.TABLA_MODIFICACIONES));
        }

        private string VendedorDe(string contacto) =>
            ((string)Valor("SELECT Vendedor FROM dbo.Clientes WHERE Empresa = @p0 AND [Nº Cliente] = @p1 AND Contacto = @p2", EMPRESA, CLIENTE, contacto))?.Trim();

        /// <summary>El guardado de «Quitar de mi listado» con tres fichas cambiadas; la 0 y la 2 se apuntan una a otra (41035).</summary>
        private async Task GuardarDejarDeVisitarCruzado()
        {
            Ficha("0", principal: true, contactoDefecto: "2", estado: 7);
            Ficha("2", principal: false, contactoDefecto: "0");
            Ficha("3", principal: false);
            using (NVEntities db = Contexto())
            {
                List<Cliente> fichas = await db.Clientes.Where(c => c.Empresa == EMPRESA && c.Nº_Cliente == CLIENTE).OrderBy(c => c.Contacto).ToListAsync().ConfigureAwait(false);
                foreach (Cliente ficha in fichas)
                {
                    ficha.Vendedor = "NV";
                    ficha.Estado = ficha.Estado == 7 ? (short)7 : (short)9;
                }
                var servicio = new ServicioDejarDeVisitar(db, A.Fake<IGestorClientes>());
                // La 2 va dos veces, como cuando el tratamiento de otro contacto la devuelve otra vez
                await servicio.Guardar("Dejar de visitar de prueba", new List<Cliente> { fichas[1], fichas[0], fichas[2], fichas[1] }).ConfigureAwait(false);
            }
        }

        private async Task DejarDeVisitar_ContactosQueSeApuntanUnoAOtro_SeGuardanTodos()
        {
            // Daniel López, 28/12/26: «Circular relationships with referential integrity constraints detected» y no se guardaba nada
            await GuardarDejarDeVisitarCruzado().ConfigureAwait(false);

            Assert.AreEqual("NV/NV/NV", VendedorDe("0") + "/" + VendedorDe("2") + "/" + VendedorDe("3"));
            Assert.AreEqual("NV", VendedorDe("2"));
            Assert.AreEqual("NV", VendedorDe("3"));
            Assert.AreEqual(2, Contar("SELECT COUNT(*) FROM dbo.Clientes WHERE Estado = 9"));
            Assert.AreEqual("2", ContactoDefectoDe("0"), "La entrega por defecto no se toca");
            Assert.AreEqual("0", ContactoDefectoDe("2"));
        }

        private async Task DejarDeVisitar_FallaUnaFichaAMitad_NoQuedaNinguna()
        {
            // Las fichas se escriben de una en una, pero en la misma transacción: si una falla, no queda ninguna
            Sql(@"CREATE TRIGGER dbo.trgPruebaFicha3 ON dbo.Clientes AFTER UPDATE AS
IF EXISTS (SELECT 1 FROM inserted WHERE Contacto = '3') RAISERROR('Fallo provocado en la ficha 3', 16, 1)");
            Exception ex = null;
            try
            {
                await GuardarDejarDeVisitarCruzado().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                ex = e;
            }
            finally
            {
                Sql("DROP TRIGGER dbo.trgPruebaFicha3");
            }
            Assert.IsNotNull(ex);
            StringAssert.Contains(ex.GetBaseException().Message, "Fallo provocado en la ficha 3");
            Assert.IsNull(VendedorDe("0"));
            Assert.IsNull(VendedorDe("2"));
            Assert.IsNull(VendedorDe("3"));
        }

        /// <summary>Lo que hace ModificarCliente con un código postal que no existe: lo crea, lo pone en la ficha y guarda todo junto.</summary>
        private async Task GuardarFichaConCodigoPostalNuevo(Func<Cliente, string> empresaDelCodigoPostal)
        {
            Ficha("0", principal: true);
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>._, A<string>._)).Returns(Task.FromResult<CodigoPostal>(null));
            using (NVEntities db = Contexto())
            {
                Cliente cliente = await db.Clientes.SingleAsync(c => c.Empresa == EMPRESA && c.Nº_Cliente == CLIENTE && c.Contacto == "0").ConfigureAwait(false);
                (CodigoPostal cp, bool esNuevo) = await new GestorClientes(servicio, null, null)
                    .AsegurarCodigoPostal(db, empresaDelCodigoPostal(cliente), "13156", "BERLIN", "BERLIN", "DE", false, null).ConfigureAwait(false);
                Assert.IsTrue(esNuevo);
                cliente.CodPostal = cp.Número.Trim();
                db.Entry(cliente).State = EntityState.Modified;
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
            }
        }

        private async Task CodigoPostalNuevoAlModificar_ConLaEmpresaDeLaFicha_SeGuardaAntesQueLaFicha()
        {
            // Caso 39292 (Laura Camacho, 22 y 23/12/26): ficha española con dirección en Berlín, CP 13156 que no está en la tabla
            await GuardarFichaConCodigoPostalNuevo(GestorClientes.EmpresaParaCodigoPostalNuevo).ConfigureAwait(false);

            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.CódigosPostales WHERE Empresa = @p0 AND [Número] = '13156' AND Pais = 'DE'", EMPRESA));
            Assert.AreEqual("13156", ((string)Valor("SELECT CodPostal FROM dbo.Clientes WHERE Empresa = @p0 AND [Nº Cliente] = @p1 AND Contacto = '0'", EMPRESA, CLIENTE)).Trim());
        }

        private async Task CodigoPostalNuevoAlModificar_ConLaEmpresaSinRelleno_ElMotivoDelFallo()
        {
            // Por qué fallaba: la ficha leída trae la empresa con su relleno («1  ») y el código postal nuevo nacía con la del DTO («1»).
            // Para Entity Framework no son la misma clave, no ve que la ficha depende del código postal y escribe antes la ficha.
            Exception ex = null;
            try
            {
                await GuardarFichaConCodigoPostalNuevo(_ => "1").ConfigureAwait(false);
            }
            catch (Exception e)
            {
                ex = e;
            }
            Assert.IsNotNull(ex, "Sin el relleno de la ficha, la clave ajena lo rechaza (si esto deja de fallar, la causa era otra)");
            StringAssert.Contains(ex.GetBaseException().Message, "FK_Clientes_CódigosPostales");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.CódigosPostales WHERE [Número] = '13156'"));
        }

        private async Task PropagarNif_Bien_CopiaElNifYElRastro()
        {
            Ficha("0", principal: true, nif: "B12345678");
            Ficha("1", principal: false);
            Ficha("2", principal: false, nif: "  ");

            await RepositorioDireccion().PropagarNif(EMPRESA, CLIENTE, new[] { "1", "2" }, "B12345678", "NUEVAVISION\\Carlos").ConfigureAwait(false);

            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.Clientes WHERE ISNULL(RTRIM([CIF/NIF]), '') <> 'B12345678'"));
            Assert.AreEqual(1, Rastros(RepositorioDireccionFacturacion.TABLA_MODIFICACIONES_NIF));
            Assert.AreEqual(0, registradas.Count);
        }

        private async Task PropagarNif_FallaElRastro_SiguenSinNif()
        {
            Ficha("0", principal: true, nif: "B12345678");
            Ficha("1", principal: false);
            Fallar("Modificaciones");

            _ = await Assert.ThrowsExceptionAsync<SqlException>(() =>
                RepositorioDireccion().PropagarNif(EMPRESA, CLIENTE, new[] { "1" }, "B12345678", "NUEVAVISION\\Carlos")).ConfigureAwait(false);

            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Clientes WHERE Contacto = '1' AND [CIF/NIF] IS NULL"));
            UnaRegistradaQueEmpieza("[Todo o nada] Copiar el NIF a los contactos del cliente 42143 deshecho");
        }

        // ---- Copiar los datos del principal ----

        private void PrincipalConCuentaYPersona()
        {
            Ficha("0", principal: true, ccc: "1");
            Ficha("1", principal: false);
            Sql("INSERT INTO dbo.CCC (Empresa, Cliente, Contacto, [Número], Pais, DC_IBAN, Entidad, Oficina, DC, [Nº Cuenta], Estado, Secuencia, Usuario) " +
                "VALUES (@p0, @p1, '0', '1', 'ES', '21', '0049', '2605', '95', '1234567890', 1, 'RCUR', 'prueba')", EMPRESA, CLIENTE);
            Sql("INSERT INTO dbo.PersonasContactoCliente (Empresa, NºCliente, Contacto, [Número], Nombre, Cargo, CorreoElectrónico, Usuario) " +
                "VALUES (@p0, @p1, '0', '1', 'LA DUEÑA', 22, 'facturas@peluqueria.com', 'prueba')", EMPRESA, CLIENTE);
        }

        private ServicioGestorClientes ServicioClientes() => new ServicioGestorClientes { CrearContextoCopiaPrincipal = Contexto };

        private async Task CopiaPrincipal_Bien_CopiaCuentasYPersonasYAsignaElCcc()
        {
            PrincipalConCuentaYPersona();

            ResultadoCopiaDatosPrincipal r = await ServicioClientes().CopiarDatosDelPrincipal(EMPRESA, CLIENTE, "1", "NUEVAVISION\\Carlos").ConfigureAwait(false);

            Assert.IsNull(r.Error, r.Error);
            Assert.AreEqual(1, r.CccsCopiados);
            Assert.AreEqual(1, r.PersonasCopiadas);
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.CCC WHERE Contacto = '1'"));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.PersonasContactoCliente WHERE Contacto = '1'"));
            Assert.AreEqual(r.CccAsignado, ((string)Valor("SELECT CCC FROM dbo.Clientes WHERE Contacto = '1'"))?.Trim());
            Assert.AreEqual(0, registradas.Count);
        }

        private async Task CopiaPrincipal_FallaElSegundoGuardado_NoQuedaNiLaCuentaNiLasPersonas()
        {
            PrincipalConCuentaYPersona();
            Fallar("Clientes");

            _ = await Assert.ThrowsExceptionAsync<System.Data.Entity.Infrastructure.DbUpdateException>(() =>
                ServicioClientes().CopiarDatosDelPrincipal(EMPRESA, CLIENTE, "1", "NUEVAVISION\\Carlos")).ConfigureAwait(false);

            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.CCC WHERE Contacto = '1'"), "La cuenta del primer guardado se ha deshecho");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.PersonasContactoCliente WHERE Contacto = '1'"));
            Assert.IsNull(Valor("SELECT CCC FROM dbo.Clientes WHERE Contacto = '1'"));
            UnaRegistradaQueEmpieza("[Todo o nada] Copiar los datos del principal al contacto 1 del cliente 42143 deshecho");
        }

        // ---- Montar kit ----

        private void ContadorYAlmacen()
        {
            Sql("INSERT INTO dbo.ContadoresGlobales (id, TraspasoAlmacén) VALUES (1, 100)");
            Sql("INSERT INTO dbo.Almacenes (Empresa, [Número], ControlUbicaciones) VALUES ('1', 'ALG', 1)");
        }

        private static List<PreExtractoProductoDTO> Kit() => new List<PreExtractoProductoDTO>
        {
            new PreExtractoProductoDTO
            {
                Empresa = EMPRESA, Almacen = "ALG", Diario = Constantes.DiariosProducto.MONTAR_KIT, Producto = "KIT1", Grupo = "COS",
                Cantidad = 1, Texto = "Montaje del kit KIT1", Usuario = "NUEVAVISION\\Carlos",
                Ubicaciones = new List<UbicacionProductoDTO>
                {
                    new UbicacionProductoDTO
                    {
                        Id = 0, Empresa = EMPRESA, Almacen = "ALG", Producto = "KIT1", Cantidad = 1,
                        Estado = Constantes.Ubicaciones.ESTADO_REGISTRO_MONTAR_KITS, Pasillo = "A", Fila = "1", Columna = "1"
                    }
                }
            }
        };

        private UbicacionService ServicioUbicacion() =>
            new UbicacionService(new ServicioExtractoProducto(), new NumeradorTraspasosSql()) { CrearContexto = Contexto };

        private int Contador() => Contar("SELECT TraspasoAlmacén FROM dbo.ContadoresGlobales WHERE id = 1");

        private async Task MontarKit_Bien_DevuelveElTraspasoYContabiliza()
        {
            ContadorYAlmacen();

            int traspaso = await ServicioUbicacion().PersistirMontarKit(Kit()).ConfigureAwait(false);

            Assert.AreEqual(101, traspaso);
            Assert.AreEqual(101, Contador());
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Ubicaciones WHERE NºTraspaso = 101"));
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.PreExtrProducto"), "prdExtrProducto se las ha llevado");
            Assert.AreEqual(0, registradas.Count);
        }

        private async Task MontarKit_FallaPrdExtrProductoConSuRollback_DevuelveCeroYNoQuedaNada()
        {
            ContadorYAlmacen();
            Fallar("prdExtrProducto");

            int traspaso = await ServicioUbicacion().PersistirMontarKit(Kit()).ConfigureAwait(false);

            Assert.AreEqual(0, traspaso, "Como antes: 0 al fallar");
            Assert.AreEqual(100, Contador(), "Ni el número de traspaso se consume");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.Ubicaciones"));
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.PreExtrProducto"));
            UnaRegistradaQueEmpieza("[Todo o nada] Montar kit deshecho: traspaso 101: ");
            StringAssert.Contains(registradas[0].Message, "No se han podido insertar los productos en la tabla ubicaciones", "Con el motivo real del procedimiento");
        }

        private async Task MontarKit_LineasSinContabilizar_LaPostcondicionDeshaceYDevuelveCero()
        {
            ContadorYAlmacen();
            Fallar("prdExtrProducto sin borrar");

            int traspaso = await ServicioUbicacion().PersistirMontarKit(Kit()).ConfigureAwait(false);

            Assert.AreEqual(0, traspaso);
            Assert.AreEqual(100, Contador());
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.Ubicaciones"));
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.PreExtrProducto"), "Lo que se habría quedado pendiente (el caso de la 1629) no se confirma");
            UnaRegistradaQueEmpieza("[Todo o nada] Montar kit deshecho: Montar kit: traspaso 101: 1 línea(s) se han quedado sin contabilizar en PreExtrProducto.");
        }

        // ---- Crear y contabilizar un diario ----

        private static List<PreExtrProducto> Lineas() => new List<PreExtrProducto>
        {
            new PreExtrProducto
            {
                Empresa = EMPRESA, Diario = "_ErrRepo", Número = "17404", Fecha = DateTime.Now, Almacén = "ALG", Grupo = "COS", Cantidad = -1,
                Delegación = "ALG", Forma_Venta = "VAR", Asiento_Automático = true, Estado = 0, NºTraspaso = 7, Texto = "Prueba",
                Usuario = "NUEVAVISION\\Carlos", Fecha_Modificación = DateTime.Now
            }
        };

        private ServicioExtractoProducto ServicioExtracto() => new ServicioExtractoProducto { CrearContexto = Contexto };

        private async Task ExtractoProducto_Bien_ContabilizaYDevuelveLoDelProcedimiento()
        {
            int r = await ServicioExtracto().CrearLineasYContabilizarDiario(Lineas()).ConfigureAwait(false);

            Assert.AreEqual(1, r);
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.PreExtrProducto"));
            Assert.AreEqual(0, registradas.Count);
        }

        private async Task ExtractoProducto_FallaElProcedimiento_RelanzaYNoQuedanLasLineas()
        {
            Fallar("prdExtrProducto");

            Exception ex = await Assert.ThrowsExceptionAsync<Exception>(() => ServicioExtracto().CrearLineasYContabilizarDiario(Lineas())).ConfigureAwait(false);

            StringAssert.Contains(ex.Message, "No se han podido insertar los productos en la tabla ubicaciones");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.PreExtrProducto"), "Las líneas guardadas antes del procedimiento no se quedan");
            UnaRegistradaQueEmpieza("[Todo o nada] Crear y contabilizar el diario _ErrRepo deshecho");
        }

        private async Task ExtractoProducto_DevuelveCeroSinLanzar_DevuelveCeroYNoQuedanLasLineas()
        {
            Fallar("prdExtrProducto devuelve 0");

            int r = await ServicioExtracto().CrearLineasYContabilizarDiario(Lineas()).ConfigureAwait(false);

            Assert.AreEqual(0, r, "Como antes: se devuelve lo que devolvió el procedimiento");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.PreExtrProducto"), "Y se deshace, como antes");
        }

        // ---- Promesa en riesgo (NestoAPI#693) tras confirmar ----

        private readonly List<EventoPromesaRiesgo> programados = new List<EventoPromesaRiesgo>();

        private async Task ConAvisoEncendido(Func<Task> prueba)
        {
            programados.Clear();
            Action<EventoPromesaRiesgo, TimeSpan> programarAntes = EventosPromesaRiesgo.Programar;
            EventosPromesaRiesgo.LeerModo = () => ModoAvisoPromesaRiesgo.Sombra;
            EventosPromesaRiesgo.Programar = (evento, retraso) => programados.Add(evento);
            try
            {
                await prueba().ConfigureAwait(false);
            }
            finally
            {
                EventosPromesaRiesgo.LeerModo = () => ModoAvisoPromesaRiesgo.Apagado;
                EventosPromesaRiesgo.Programar = programarAntes;
            }
        }

        private void UnoProgramadoDelDiario()
        {
            Assert.AreEqual(1, programados.Count, "Un solo evento");
            CollectionAssert.AreEqual(new[] { "17404" }, programados[0].Productos.ToArray());
            Assert.AreEqual("movimiento de stock (diario _ErrRepo)", programados[0].Descripcion, "Lo que se anota no cambia");
        }

        private Task PromesaRiesgo_TransaccionDelLlamanteDeshecha_NoSeProgramaNada() => ConAvisoEncendido(async () =>
        {
            using (NVEntities db = Contexto())
            using (DbContextTransaction transaccion = db.Database.BeginTransaction())
            {
                int r = await ServicioExtracto().CrearLineasYContabilizarDiario(Lineas(), db).ConfigureAwait(false);
                Assert.AreEqual(1, r);
                Assert.AreEqual(0, programados.Count, "Dentro de la transacción no se programa");
                transaccion.Rollback();
            }
            Assert.AreEqual(0, programados.Count, "Deshecha: no se avisa de un movimiento que no ha ocurrido");
        });

        private Task PromesaRiesgo_TransaccionDelLlamanteConfirmada_SeProgramaUnaVezTrasElCommit() => ConAvisoEncendido(async () =>
        {
            using (NVEntities db = Contexto())
            using (DbContextTransaction transaccion = db.Database.BeginTransaction())
            {
                _ = await ServicioExtracto().CrearLineasYContabilizarDiario(Lineas(), db).ConfigureAwait(false);
                Assert.AreEqual(0, programados.Count, "Antes del Commit, nada");
                transaccion.Commit();
            }
            UnoProgramadoDelDiario();
        });

        private Task PromesaRiesgo_SinTransaccion_SeProgramaAlMomentoComoAntes() => ConAvisoEncendido(async () =>
        {
            using (NVEntities db = Contexto())
            {
                _ = await ServicioExtracto().CrearLineas(db, Lineas()).ConfigureAwait(false);
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
                int r = await ServicioExtracto().ContabilizarDiario(db, EMPRESA, "_ErrRepo", "NUEVAVISION\\Carlos").ConfigureAwait(false);
                Assert.AreEqual(1, r);
                UnoProgramadoDelDiario();
            }
        });

        private Task PromesaRiesgo_NucleoConfirma_SeProgramaUnaVez() => ConAvisoEncendido(async () =>
        {
            int r = await ServicioExtracto().CrearLineasYContabilizarDiario(Lineas()).ConfigureAwait(false);

            Assert.AreEqual(1, r);
            UnoProgramadoDelDiario();
        });

        private Task PromesaRiesgo_NucleoDeshacePorLaPostcondicion_NoSePrograma() => ConAvisoEncendido(async () =>
        {
            Fallar("prdExtrProducto sin borrar");

            _ = await Assert.ThrowsExceptionAsync<PostcondicionIncumplidaException>(() => ServicioExtracto().CrearLineasYContabilizarDiario(Lineas())).ConfigureAwait(false);

            Assert.AreEqual(0, programados.Count, "El procedimiento terminó bien, pero el núcleo lo ha deshecho: no se avisa");
        });

        private Task PromesaRiesgo_TransaccionAmbienteSinCompletar_NoSePrograma() => ConAvisoEncendido(async () =>
        {
            using (var ambito = new System.Transactions.TransactionScope(System.Transactions.TransactionScopeAsyncFlowOption.Enabled))
            using (NVEntities db = Contexto())
            {
                _ = await ServicioExtracto().CrearLineasYContabilizarDiario(Lineas(), db).ConfigureAwait(false);
                Assert.AreEqual(0, programados.Count);
            }
            Assert.AreEqual(0, programados.Count, "Sin Complete se deshace: no se avisa");
        });

        private Task PromesaRiesgo_TransaccionAmbienteCompletada_SeProgramaUnaVez() => ConAvisoEncendido(async () =>
        {
            using (var ambito = new System.Transactions.TransactionScope(System.Transactions.TransactionScopeAsyncFlowOption.Enabled))
            {
                using (NVEntities db = Contexto())
                {
                    _ = await ServicioExtracto().CrearLineasYContabilizarDiario(Lineas(), db).ConfigureAwait(false);
                }
                Assert.AreEqual(0, programados.Count, "Antes de completar, nada");
                ambito.Complete();
            }
            UnoProgramadoDelDiario();
        });

        // ---- Carlos 14/12/26: el enlace pendiente sigue a las líneas ----

        private const int ORIGEN = 926042;
        private const int DESTINO = 926037;

        private void PedidosDelEnlace(bool origenConLineaViva)
        {
            Sql("INSERT INTO dbo.CabPedidoVta (Empresa, [Número], [Nº Cliente], Contacto) VALUES (@p0, @p1, @p2, '0'), (@p0, @p3, @p2, '0')",
                EMPRESA, ORIGEN, CLIENTE, DESTINO);
            Sql("SET IDENTITY_INSERT dbo.LinPedidoVta ON; " +
                "INSERT INTO dbo.LinPedidoVta (Empresa, [Número], [Nº Orden], Estado, Total) VALUES (@p0, @p1, 1, -1, 200), (@p0, @p2, 2, @p3, 50); " +
                "SET IDENTITY_INSERT dbo.LinPedidoVta OFF;", EMPRESA, DESTINO, ORIGEN, origenConLineaViva ? -1 : 4);
            // Uno pendiente (sigue a las líneas) y uno cobrado (no: va por su prepago o por el extracto)
            Sql("INSERT INTO dbo.PagosTPV (NumeroOrden, Tipo, Empresa, Cliente, Importe, Estado, FechaCreacion, Descripcion, EmpresaPedido, Pedido) VALUES " +
                "('A1B2C3D4E5F6', 'TPVVirtual', @p0, @p1, 95.59, 'Pendiente', GETDATE(), 'PAGO PEDIDO 926042', @p0, @p2), " +
                "('B1B2C3D4E5F6', 'TPVVirtual', @p0, @p1, 10, 'Autorizado', GETDATE(), 'PAGO PEDIDO 926042', @p0, @p2)", EMPRESA, CLIENTE, ORIGEN);
        }

        private int PedidoDelEnlace(string orden) => Contar("SELECT Pedido FROM dbo.PagosTPV WHERE NumeroOrden = @p0", orden);

        private async Task EnlacePendiente_OrigenVacio_PasaAlDestinoConRastro_YSuCobroVaAlDestino()
        {
            PedidosDelEnlace(origenConLineaViva: false); // la del origen está facturada: no cuenta como viva
            using (NVEntities db = Contexto())
            {
                using (System.Data.Entity.DbContextTransaction tx = db.Database.BeginTransaction())
                {
                    _ = TrasladoPrepagos.SiQuedaSinLineas(db, EMPRESA, ORIGEN, DESTINO, "prueba", TrasladoPrepagos.MOTIVO_AGRUPAR);
                    tx.Commit();
                }
                Assert.AreEqual(DESTINO, PedidoDelEnlace("A1B2C3D4E5F6"), "el pendiente sigue a las líneas");
                Assert.AreEqual(ORIGEN, PedidoDelEnlace("B1B2C3D4E5F6"), "el cobrado no se mueve");
                Assert.AreEqual("PAGO PEDIDO 926042", ((string)Valor("SELECT Descripcion FROM dbo.PagosTPV WHERE NumeroOrden = 'A1B2C3D4E5F6'"))?.Trim(), "la descripción no se toca");
                Assert.AreEqual(1, Rastros("PagosTPV"));
                StringAssert.Contains((string)Valor("SELECT Anterior FROM dbo.Modificaciones WHERE Tabla = 'PagosTPV'"), "A1B2C3D4E5F6");

                // El cliente paga después: el cobro (#849) lee el pedido guardado, que ya es el destino, y va a su prepago
                int id = Contar("SELECT Id FROM dbo.PagosTPV WHERE NumeroOrden = 'A1B2C3D4E5F6'");
                var pago = new PagoTPV { Id = id, Tipo = "TPVVirtual", Empresa = EMPRESA, Cliente = CLIENTE, Importe = 95.59m, NumeroOrden = "A1B2C3D4E5F6", PagosTPV_Efectos = new List<PagoTPV_Efecto>() };
                NestoAPI.Infraestructure.Pagos.DatosPedidoCobroEnlace datos = await NestoAPI.Infraestructure.Pagos.LectorPedidoCobroEnlace.Leer(pago, db).ConfigureAwait(false);
                NestoAPI.Infraestructure.Pagos.DecisionCobroEnlace decision = NestoAPI.Infraestructure.Pagos.ReglaCobroEnlaceAlPrepago.Decidir(pago, datos);
                Assert.AreEqual(DESTINO, datos.Pedido);
                Assert.IsTrue(decision.AlPrepago, decision.Motivo);
                Assert.AreEqual(DESTINO, decision.Pedido);
            }
        }

        private void EnlacePendiente_OrigenConLineasVivas_SeQueda()
        {
            PedidosDelEnlace(origenConLineaViva: true);
            using (NVEntities db = Contexto())
            using (System.Data.Entity.DbContextTransaction tx = db.Database.BeginTransaction())
            {
                _ = TrasladoPrepagos.SiQuedaSinLineas(db, EMPRESA, ORIGEN, DESTINO, "prueba", TrasladoPrepagos.MOTIVO_UNIR);
                tx.Commit();
            }
            Assert.AreEqual(ORIGEN, PedidoDelEnlace("A1B2C3D4E5F6"));
            Assert.AreEqual(0, Rastros("PagosTPV"));
        }

        private void EnlacePendiente_TransaccionDeshecha_NoSeMueveNada()
        {
            PedidosDelEnlace(origenConLineaViva: false);
            using (NVEntities db = Contexto())
            using (System.Data.Entity.DbContextTransaction tx = db.Database.BeginTransaction())
            {
                _ = TrasladoPrepagos.SiQuedaSinLineas(db, EMPRESA, ORIGEN, DESTINO, "prueba", TrasladoPrepagos.MOTIVO_UNIR);
                tx.Rollback();
            }
            Assert.AreEqual(ORIGEN, PedidoDelEnlace("A1B2C3D4E5F6"), "va en la transacción de quien llama");
            Assert.AreEqual(0, Rastros("PagosTPV"));
        }

        // ---- Envíos perdidos (17/12/26) ----

        private const int ENVIO_PERDIDO = 252100;
        private const int PEDIDO_PERDIDO = 930500;

        /// <summary>El doble de la contabilidad: apunta las líneas en AsientosPrueba con el MISMO contexto (la misma transacción) y da el asiento 77.</summary>
        private sealed class ContabilidadPrueba : NestoAPI.Infraestructure.Contabilidad.IContabilidadService
        {
            public bool Fallar { get; set; }
            public async Task<int> CrearLineasYContabilizarDiario(List<PreContabilidad> lineas, NVEntities db)
            {
                foreach (PreContabilidad l in lineas)
                {
                    _ = await db.Database.ExecuteSqlCommandAsync("INSERT INTO dbo.AsientosPrueba (Diario, Cuenta, Debe, Haber) VALUES (@p0, @p1, @p2, @p3)",
                        l.Diario, l.Nº_Cuenta, l.Debe, l.Haber);
                }
                if (Fallar)
                {
                    throw new InvalidOperationException("Fallo provocado en prdContabilizar");
                }
                return 77;
            }
            public Task ContabilizarComisionesTarjetas(List<NestoAPI.Models.Bancos.MovimientoTPVDTO> movimientosTPV) => throw new NotSupportedException();
            public Task<int> ContabilizarDiario(string empresa, string diario, string usuario) => throw new NotSupportedException();
            public Task<int> ContabilizarDiario(NVEntities db, string empresa, string diario, string usuario) => throw new NotSupportedException();
            public Task<int> CrearLineas(List<PreContabilidad> lineas) => throw new NotSupportedException();
            public Task<int> CrearLineas(NVEntities db, List<PreContabilidad> lineas) => throw new NotSupportedException();
            public Task<int> CrearLineasYContabilizarDiario(List<PreContabilidad> lineas) => throw new NotSupportedException();
            public Task<HashSet<string>> LeerFormasPago(string empresa) => throw new NotSupportedException();
            public Task<List<NestoAPI.Infraestructure.Contabilidad.FichaClienteEstado>> LeerEstadoFichasCliente(List<string> clientes) => throw new NotSupportedException();
            public Task<string> LeerProveedorPorNif(string nifProveedor) => throw new NotSupportedException();
            public Task<string> LeerProveedorPorNombre(string nombreProveedor) => throw new NotSupportedException();
            public Task<NestoAPI.Models.Bancos.ExtractoProveedorDTO> PagoPendienteUnico(string proveedor, decimal importe) => throw new NotSupportedException();
            public Task<bool> PersistirCuaderno43(NestoAPI.Models.ApuntesBanco.ContenidoCuaderno43 contenido) => throw new NotSupportedException();
            public Task<bool> PersistirMovimientosTPV(List<NestoAPI.Models.Bancos.MovimientoTPVDTO> movimientosTPV) => throw new NotSupportedException();
            public Task<List<NestoAPI.Models.Bancos.MovimientoTPVDTO>> BloquearYLeerMovimientosTPVCargados(List<DateTime> fechasCaptura) => throw new NotSupportedException();
            public Task<bool> PuntearPorImporte(string empresa, string cuenta, decimal importe) => throw new NotSupportedException();
            public Task<int> NumeroRecibosRemesa(int remesa) => throw new NotSupportedException();
            public Task<decimal> SaldoFinal(string entidad, string oficina, string cuenta, DateTime fecha) => throw new NotSupportedException();
            public Task<decimal> SaldoInicial(string entidad, string oficina, string cuenta, DateTime fecha) => throw new NotSupportedException();
        }

        private void PedidoPerdido()
        {
            Sql("INSERT INTO dbo.ContadoresGlobales (id, Pedidos) VALUES (1, 950000)");
            Sql("INSERT INTO dbo.CabPedidoVta (Empresa, [Número], [Nº Cliente], Contacto) VALUES (@p0, @p1, @p2, '0')", EMPRESA, PEDIDO_PERDIDO, CLIENTE);
            Sql("SET IDENTITY_INSERT dbo.LinPedidoVta ON; " +
                "INSERT INTO dbo.LinPedidoVta (Empresa, [Número], [Nº Orden], [Nº Cliente], Contacto, Estado, TipoLinea, Producto, Texto, Cantidad, Precio, Bruto, " +
                "[Base Imponible], Total, [Almacén], Grupo, Coste, YaFacturado) VALUES " +
                "(@p0, @p1, 1, @p2, '0', 4, 1, 'P1', 'Producto uno', 2, 10, 20, 20, 24.2, 'ALG', 'COS', 6, 1), " +
                "(@p0, @p1, 2, @p2, '0', 4, 1, 'P2', 'Producto dos', 1, 5, 5, 5, 6.05, 'ALG', 'COS', 2, 1); " +
                "SET IDENTITY_INSERT dbo.LinPedidoVta OFF;", EMPRESA, PEDIDO_PERDIDO, CLIENTE);
        }

        private async Task<RegistroPerdidoHechoPrueba> RegistrarPerdido(bool fallarAsiento = false)
        {
            using (NVEntities db = Contexto())
            {
                var escritura = new EscrituraEnviosPerdidosSql(db, new ContabilidadPrueba { Fallar = fallarAsiento },
                    new GestorPedidosVenta(new ServicioPedidosVentaSinBase()))
                {
                    FechaEntregaAjustada = (fecha, ruta, almacen) => fecha
                };
                var lineas = new List<LineaAReponer>
                {
                    new LineaAReponer { Linea = LineaPerdida(1, "P1", 2, 6m), Cantidad = 2 },
                    new LineaAReponer { Linea = LineaPerdida(2, "P2", 1, 2m), Cantidad = 1 }
                };
                RegistroPerdidoHecho hecho = await escritura.RegistrarReponerAsync(new PlanReponerPerdido
                {
                    Registro = new EnvioPerdidoDTO
                    {
                        Envio = ENVIO_PERDIDO, Empresa = EMPRESA, Pedido = PEDIDO_PERDIDO, Cliente = CLIENTE, Contacto = "0", Agencia = 1,
                        Solucion = SolucionesEnvioPerdido.REPONER, Estado = EstadosEnvioPerdido.REGISTRADO, Coste = 14m, FechaEnvio = new DateTime(2026, 12, 10),
                        CuentaCoste = "62400016",
                        Lineas = lineas.Select(l => new LineaPerdida { NumeroOrden = l.Linea.NumeroOrden, Producto = l.Linea.Producto, Cantidad = l.Cantidad, CosteUnitario = l.CosteUnitario, Grupo = "COS" }).ToList()
                    },
                    NombreAgencia = "GLS",
                    Lineas = lineas,
                    CuentaGasto = "62400016",
                    CuentasVariacion = new Dictionary<string, string> { ["COS"] = "61000001" },
                    Usuario = "prueba",
                    Hoy = new DateTime(2026, 12, 17)
                }).ConfigureAwait(false);
                return new RegistroPerdidoHechoPrueba { Nota = hecho.Nota, Asiento = hecho.Asiento };
            }
        }

        private sealed class RegistroPerdidoHechoPrueba
        {
            public int Nota { get; set; }
            public int? Asiento { get; set; }
        }

        private static LineaEnvioPerdidoLeida LineaPerdida(int orden, string producto, int cantidad, decimal coste) => new LineaEnvioPerdidoLeida
        {
            Empresa = EMPRESA, Pedido = PEDIDO_PERDIDO, NumeroOrden = orden, TipoLinea = 1, Producto = producto, Cantidad = cantidad, Coste = coste,
            Grupo = "COS", CentroCoste = "CA", Departamento = "ADM", Delegacion = "ALG"
        };

        /// <summary>Sin IVA en la cabecera de prueba el gestor no pregunta nada; si preguntara, que falle en vez de ir a otra base.</summary>
        private sealed class ServicioPedidosVentaSinBase : ServicioPedidosVenta
        {
        }

        private int NadaDelPerdido() =>
            Contar("SELECT COUNT(*) FROM dbo.CabPedidoVta WHERE [Número] <> @p0", PEDIDO_PERDIDO)
            + Contar("SELECT COUNT(*) FROM dbo.LinPedidoVta WHERE [Número] <> @p0", PEDIDO_PERDIDO)
            + Contar("SELECT COUNT(*) FROM dbo.EnviosAgenciaPerdidos")
            + Contar("SELECT COUNT(*) FROM dbo.EnviosHistoria")
            + Contar("SELECT COUNT(*) FROM dbo.AsientosPrueba");

        private async Task EnvioPerdido_Bien_NotaFilaHistoriaYAsiento()
        {
            PedidoPerdido();
            RegistroPerdidoHechoPrueba hecho = await RegistrarPerdido();

            Assert.AreEqual(950001, hecho.Nota);
            Assert.AreEqual(77, hecho.Asiento);
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.CabPedidoVta WHERE [Número] = @p0 AND NotaEntrega = 1 AND PedidoOrigen = @p1", hecho.Nota, PEDIDO_PERDIDO));
            Assert.AreEqual(2, Contar("SELECT COUNT(*) FROM dbo.LinPedidoVta WHERE [Número] = @p0 AND YaFacturado = 1", hecho.Nota));
            Assert.AreEqual(3, Contar("SELECT SUM(Cantidad) FROM dbo.LinPedidoVta WHERE [Número] = @p0", hecho.Nota));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.EnviosAgenciaPerdidos WHERE Envio = @p0 AND NotaReposicion = @p1 AND AsientoCoste = 77 AND Estado = 'Registrado'",
                ENVIO_PERDIDO, hecho.Nota));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.EnviosHistoria WHERE NumeroEnvio = @p0 AND Campo = 'Perdido' AND Observaciones NOT LIKE '%€%'", ENVIO_PERDIDO));
            Assert.AreEqual(1, Rastros(ReglasEnvioPerdido.TABLA_RASTRO));
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.Modificaciones WHERE Tabla = @p0 AND Nuevo LIKE '%Coste%'", ReglasEnvioPerdido.TABLA_RASTRO),
                "El rastro no lleva el coste");
            Assert.AreEqual(14, Contar("SELECT CAST(SUM(Debe) AS int) FROM dbo.AsientosPrueba WHERE Diario = '_PerdAgen' AND Cuenta = '62400016'"));
            StringAssert.Contains((string)Valor("SELECT Comentarios FROM dbo.CabPedidoVta WHERE [Número] = @p0", hecho.Nota), ReglasEnvioPerdido.PREFIJO_COMENTARIO);
        }

        private async Task EnvioPerdido_FallaElRastro_NoQuedaNiLaNotaNiLaFila()
        {
            PedidoPerdido();
            Fallar("Modificaciones");

            Exception error = null;
            try
            {
                _ = await RegistrarPerdido();
            }
            catch (Exception ex)
            {
                error = ex;
            }

            Assert.IsNotNull(error, "Tiene que relanzar");
            Assert.AreEqual(0, NadaDelPerdido());
            Assert.AreEqual(950000, Contar("SELECT Pedidos FROM dbo.ContadoresGlobales"), "El contador vuelve atrás con la transacción");
        }

        private async Task EnvioPerdido_FallaElAsiento_NoQuedaNiLaNotaNiLaFila()
        {
            PedidoPerdido();

            Exception error = null;
            try
            {
                _ = await RegistrarPerdido(fallarAsiento: true);
            }
            catch (Exception ex)
            {
                error = ex;
            }

            Assert.IsNotNull(error);
            Assert.AreEqual(0, NadaDelPerdido());
        }

        // ---- Envío perdido: la caja ha vuelto ----

        private void PerdidoRegistrado(string aparecido = null)
        {
            Sql("INSERT INTO dbo.ContadoresGlobales (id, TraspasoAlmacén) VALUES (1, 100)");
            Sql("INSERT INTO dbo.Almacenes (Empresa, [Número], ControlUbicaciones) VALUES ('1', 'ALG', 1)");
            Sql("INSERT INTO dbo.Productos (Empresa, [Número], Grupo, Ubicar) VALUES ('1', 'P1', 'COS', 1), ('1', 'P2', 'COS', 0)");
            Sql("INSERT INTO dbo.EnviosAgenciaPerdidos (Envio, Empresa, Pedido, Cliente, Contacto, Agencia, Solucion, Estado, NotaReposicion, AsientoCoste, " +
                "Aparecido, UsuarioRegistro) VALUES (@p0, @p1, @p2, @p3, '0', 1, 'Reponer', 'Registrado', 950001, 77, @p4, 'otra')",
                ENVIO_PERDIDO, EMPRESA, PEDIDO_PERDIDO, CLIENTE, (object)aparecido ?? DBNull.Value);
        }

        private async Task<HaVueltoPerdidoHecho> HaVuelto(bool fallarAsiento = false)
        {
            using (NVEntities db = Contexto())
            {
                var escritura = new EscrituraEnviosPerdidosSql(db, new ContabilidadPrueba { Fallar = fallarAsiento },
                    new GestorPedidosVenta(new ServicioPedidosVentaSinBase()), new ServicioExtractoProducto(), new NumeradorTraspasosSql());
                LineaEnvioPerdidoLeida p1 = LineaPerdida(1, "P1", 2, 6m);
                p1.Almacen = "ALG";
                LineaEnvioPerdidoLeida p2 = LineaPerdida(2, "P2", 1, 2m);
                p2.Almacen = "ALG";
                var lineas = new List<LineaAReponer>
                {
                    new LineaAReponer { Linea = p1, Cantidad = 2 },
                    new LineaAReponer { Linea = p2, Cantidad = 1 }
                };
                var registro = new EnvioPerdidoDTO
                {
                    Envio = ENVIO_PERDIDO, Empresa = EMPRESA, Pedido = PEDIDO_PERDIDO, Cliente = CLIENTE, Contacto = "0", Agencia = 1,
                    Solucion = SolucionesEnvioPerdido.REPONER, Estado = EstadosEnvioPerdido.REGISTRADO, NotaReposicion = 950001, AsientoCoste = 77
                };
                return await escritura.HaVueltoAsync(registro, "GLS", lineas, "62400016", new Dictionary<string, string> { ["COS"] = "61000001" },
                    "NUEVAVISION\\Andre", "En el muelle", new DateTime(2026, 12, 17)).ConfigureAwait(false);
            }
        }

        private int NadaDelHaVuelto() =>
            Contar("SELECT COUNT(*) FROM dbo.PreExtrProducto")
            + Contar("SELECT COUNT(*) FROM dbo.Ubicaciones")
            + Contar("SELECT COUNT(*) FROM dbo.AsientosPrueba")
            + Contar("SELECT COUNT(*) FROM dbo.EnviosHistoria")
            + Contar("SELECT COUNT(*) FROM dbo.EnviosAgenciaPerdidos WHERE Aparecido IS NOT NULL")
            + (Contar("SELECT TraspasoAlmacén FROM dbo.ContadoresGlobales WHERE id = 1") - 100);

        private async Task EnvioPerdidoHaVuelto_Bien_StockUbicacionContraasientoYFila()
        {
            PerdidoRegistrado();

            HaVueltoPerdidoHecho hecho = await HaVuelto().ConfigureAwait(false);

            Assert.AreEqual(101, hecho.Traspaso);
            Assert.AreEqual(77, hecho.Contraasiento);
            Assert.AreEqual(2, hecho.PendientesDeUbicar, "Solo P1 se ubica");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.PreExtrProducto"), "prdExtrProducto se las ha llevado");
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Ubicaciones WHERE [Número] = 'P1' AND Cantidad = 2 AND Estado = 2"), "P1 pendiente de ubicar");
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Ubicaciones"), "P2 no se ubica");
            Assert.AreEqual(14, Contar("SELECT CAST(SUM(Haber) AS int) FROM dbo.AsientosPrueba WHERE Diario = '_PerdAgen' AND Cuenta = '62400016'"),
                "El coste, al revés: al Haber de la cuenta de la agencia");
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.EnviosAgenciaPerdidos WHERE Envio = @p0 AND Aparecido = 'HaVuelto' AND AsientoDeshecho = 77 " +
                "AND Estado = 'Registrado' AND NotaReposicion = 950001", ENVIO_PERDIDO));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.EnviosHistoria WHERE NumeroEnvio = @p0 AND Campo = 'Perdido' AND Observaciones NOT LIKE '%€%'", ENVIO_PERDIDO));
            Assert.AreEqual(1, Rastros(ReglasEnvioPerdido.TABLA_RASTRO));
            Assert.AreEqual(0, registradas.Count);
        }

        private async Task EnvioPerdidoHaVuelto_FallaPrdExtrProducto_NoQuedaNada()
        {
            PerdidoRegistrado();
            Fallar("prdExtrProducto");

            Exception error = null;
            try
            {
                _ = await HaVuelto().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                error = ex;
            }

            Assert.IsNotNull(error, "Tiene que relanzar");
            Assert.AreEqual(0, NadaDelHaVuelto());
        }

        private async Task EnvioPerdidoHaVuelto_FallaElContraasiento_NoEntraElStock()
        {
            PerdidoRegistrado();

            Exception error = null;
            try
            {
                _ = await HaVuelto(fallarAsiento: true).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                error = ex;
            }

            Assert.IsNotNull(error);
            Assert.AreEqual(0, NadaDelHaVuelto());
        }

        private async Task EnvioPerdidoHaVuelto_YaAparecido_409SinTocarNada()
        {
            PerdidoRegistrado(AparicionesEnvioPerdido.ENTREGADO);

            NestoAPI.Infraestructure.Exceptions.NestoBusinessException error = null;
            try
            {
                _ = await HaVuelto().ConfigureAwait(false);
            }
            catch (NestoAPI.Infraestructure.Exceptions.NestoBusinessException ex)
            {
                error = ex;
            }

            Assert.IsNotNull(error);
            Assert.AreEqual(System.Net.HttpStatusCode.Conflict, error.StatusCode);
            Assert.AreEqual(CodigosEnvioPerdido.PASO_NO_PERMITIDO, error.Context?.ErrorCode);
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.PreExtrProducto") + Contar("SELECT COUNT(*) FROM dbo.Ubicaciones") + Contar("SELECT COUNT(*) FROM dbo.AsientosPrueba"));
            Assert.AreEqual(100, Contar("SELECT TraspasoAlmacén FROM dbo.ContadoresGlobales WHERE id = 1"));
        }

        // ---- CV2600877 (30/12/26): completar los datos fiscales de una factura que se creó sin ellos ----

        /// <summary>Devuelve el nombre que tenía la factura EN LA BD (otra conexión) cuando se mandaba a Verifactu; null si no se mandó.</summary>
        private async Task<string> CompletarDatosFiscales()
        {
            Ficha("0", true, nif: "44148510X");
            Sql("INSERT INTO dbo.CabFacturaVta (Empresa, [Número], Serie, [Nº Cliente], Contacto, Fecha, CifNif, VerifactuEstado, VerifactuUltimoError) " +
                "VALUES (@p0, 'CV2600877', 'CV', @p1, '0', '20261218', '44148510X', 'SinDatosFiscales', 'Sin nombre')", EMPRESA, CLIENTE);
            string alEnviar = null;
            using (NVEntities db = Contexto())
            {
                _ = await new NestoAPI.Infraestructure.Verifactu.ServicioFacturasPendientesVerifactu(db, f =>
                {
                    alEnviar = (string)Valor("SELECT NombreFiscal FROM dbo.CabFacturaVta");
                    return Task.FromResult(new NestoAPI.Infraestructure.Verifactu.VerifactuResponse { Exitoso = true, Uuid = "u" });
                }).CompletarDatosFiscales("1", "CV2600877", false, "NUEVAVISION\\Laura").ConfigureAwait(false);
            }
            return alEnviar;
        }

        private async Task CompletarDatosFiscales_Bien_QuedaConNombreYRastroAntesDeEnviarla()
        {
            Assert.AreEqual("PELUQUERIA", await CompletarDatosFiscales().ConfigureAwait(false), "Se manda con lo escrito ya confirmado");
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.CabFacturaVta WHERE NombreFiscal = 'PELUQUERIA' AND VerifactuEstado IS NULL AND VerifactuUltimoError IS NULL"));
            Assert.AreEqual(1, Rastros("CabFacturaVta"));
        }

        private async Task CompletarDatosFiscales_FallaElRastro_LaFacturaSigueIgualYNoSeEnvia()
        {
            Fallar("Modificaciones");
            bool fallo = false;
            try
            {
                _ = await CompletarDatosFiscales().ConfigureAwait(false);
            }
            catch (Exception)
            {
                fallo = true;
            }
            Assert.IsTrue(fallo);
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.CabFacturaVta WHERE NombreFiscal IS NULL AND VerifactuEstado = 'SinDatosFiscales'"));
        }

        // ---- Nesto#669 (30/12/26): los códigos de las tablas maestras ----

        private async Task<List<NestoAPI.Infraestructure.Maestros.CodigoMaestroDTO>> Codigos(string campo)
            => (await new NestoAPI.Infraestructure.Maestros.ServicioCodigosMaestros(
                    new NestoAPI.Infraestructure.Maestros.LectorCodigosMaestrosSql { CrearContexto = Contexto },
                    new System.Runtime.Caching.MemoryCache("CodigosMaestrosLocalDb"))
                .Leer("1", campo).ConfigureAwait(false)).Campos.Single().Codigos;

        private async Task CodigosMaestros_CentrosCosteYDepartamentos_ConLoQueRellenanYDeQueDependen()
        {
            Sql("INSERT INTO dbo.CentrosCoste (Empresa, [Número], [Descripción], [Delegación], Departamento, Estado) VALUES " +
                "('1', 'CA', 'Carlos', 'ALG', 'ADM', 0), ('1', 'am', 'Antiguo', NULL, NULL, -1), ('3', 'ZZ', 'Otra empresa', 'ALG', 'ADM', 0)");
            Sql("INSERT INTO dbo.Departamentos (Empresa, [Delegación], [Número], [Descripción]) VALUES " +
                "('1', 'REI', 'ADM', 'Administración Reina'), ('1', 'ALG', 'ADM', 'Administración'), ('3', 'ALG', 'XXX', 'Otra empresa')");

            List<NestoAPI.Infraestructure.Maestros.CodigoMaestroDTO> centros = await Codigos("CentroCoste").ConfigureAwait(false);
            CollectionAssert.AreEqual(new[] { "am", "CA" }, centros.Select(c => c.Codigo).ToArray());
            Assert.IsTrue(centros[0].Anulado && !centros[1].Anulado);
            Assert.IsNull(centros[0].Rellena);
            Assert.AreEqual("Carlos", centros[1].Descripcion);
            Assert.AreEqual("ALG", centros[1].Rellena["Delegacion"]);
            Assert.AreEqual("ADM", centros[1].Rellena["Departamento"]);
            Assert.IsNull(centros[1].DependeDe);

            List<NestoAPI.Infraestructure.Maestros.CodigoMaestroDTO> departamentos = await Codigos("Departamento").ConfigureAwait(false);
            CollectionAssert.AreEqual(new[] { "ALG ADM Administración", "REI ADM Administración Reina" },
                departamentos.Select(d => $"{d.DependeDe["Delegacion"]} {d.Codigo} {d.Descripcion}").ToArray());
            Assert.IsTrue(departamentos.All(d => d.Rellena == null));
        }

        /// <summary>Las consultas de la medición nocturna que leen por el contexto, contra SQL de verdad: que valen y que la muestra encuentra los datos.</summary>
        private async Task MedicionDeConsultas_LaMuestraYLasDelPickingValen()
        {
            DateTime ahora = new DateTime(2026, 12, 30, 4, 30, 0);
            Func<NVEntities> anterior = NestoAPI.Infraestructure.Diagnostico.CatalogoMedicionConsultas.CrearContexto;
            NestoAPI.Infraestructure.Diagnostico.CatalogoMedicionConsultas.CrearContexto = Contexto;
            try
            {
                async Task<List<NestoAPI.Infraestructure.Diagnostico.ResultadoConsultaMedida>> Medir(params string[] letras)
                {
                    var lista = new List<NestoAPI.Infraestructure.Diagnostico.ConsultaAMedir>();
                    NestoAPI.Infraestructure.Diagnostico.CatalogoMedicionConsultas.AgregarRecientes(lista, ahora);
                    return (await NestoAPI.Infraestructure.Diagnostico.MedidorConsultas.MedirAsync(lista.Where(c => letras.Contains(c.Nombre.Split('.')[0])),
                        () => ahora, null).ConfigureAwait(false)).Consultas;
                }

                // Sin datos: ninguna falla, y las que los necesitan dicen que no se han medido
                List<NestoAPI.Infraestructure.Diagnostico.ResultadoConsultaMedida> r = await Medir("aa", "ab", "ac", "ae", "ag", "ah", "ai").ConfigureAwait(false);
                Assert.IsTrue(r.All(c => !c.Fallo), string.Join(" | ", r.Where(c => c.Fallo).Select(c => c.Nombre + ": " + c.Error)));
                Assert.AreEqual(4, r.Count(c => c.Detalle != null && c.Detalle.Contains("no se ha medido")));

                Sql("INSERT INTO dbo.ExtractoCliente (Empresa, [Número], Contacto, TipoApunte, [Nº Documento], FormaPago, ImportePdte, FechaVto) VALUES ('1', @p0, '0', '2', 'NV2600001', 'RCB', 100, @p1)",
                    CLIENTE, ahora.AddDays(-10));
                r = await Medir("aa", "ab", "ag", "ah", "ai").ConfigureAwait(false);
                Assert.IsTrue(r.All(c => !c.Fallo), string.Join(" | ", r.Where(c => c.Fallo).Select(c => c.Nombre + ": " + c.Error)));
                StringAssert.Contains(r[0].Detalle, "Cliente " + CLIENTE);
                Assert.AreEqual(1, r[1].Filas);
                StringAssert.Contains(r[2].Detalle, "De 1 facturas");
                StringAssert.Contains(r[3].Detalle, "De 1 facturas");
                Assert.AreEqual(1, r[4].Filas);
            }
            finally
            {
                NestoAPI.Infraestructure.Diagnostico.CatalogoMedicionConsultas.CrearContexto = anterior;
            }
        }

        private void SeriesDePrueba() => Sql("INSERT INTO dbo.Series (Empresa, [Número], [Descripción], [Factura Inicial], Contador) VALUES " +
            "('1', 'NV', 'Nueva Visión', '2600000', '2620677'), ('1', 'RC', 'Rectificativas', '2600000', '2600000'), ('3', 'GB', 'Global', '2500000', '2500010'), ('6', 'AN', 'Año nuevo', '2600000', '2700004')");

        private string LasSeries() => (string)Valor("SELECT (SELECT CAST(RTRIM(Empresa) + RTRIM([Número]) + ' ' + RTRIM([Factura Inicial]) + ' ' + RTRIM(Contador) + ';' AS varchar(60)) FROM dbo.Series ORDER BY Empresa, [Número] FOR XML PATH(''))");

        private async Task SeriesCambioDeAnio_ComoElUpdateDeSiempre_IdempotenteYSinBajar()
        {
            var servicio = new NestoAPI.Infraestructure.Facturas.CambioAnio.ServicioCambioAnioSeries(Contexto);
            SeriesDePrueba();
            Sql("UPDATE dbo.Series SET [Factura Inicial] = '2700000'");
            string aMano = LasSeries();
            Sql("DELETE FROM dbo.Series");
            SeriesDePrueba();
            string antes = LasSeries();

            NestoAPI.Infraestructure.Facturas.CambioAnio.ResultadoCambioAnioSeriesDTO r = await servicio.Cambiar(2027, true, "Carlos").ConfigureAwait(false);
            Assert.AreEqual(4, r.Cambios.Count);
            Assert.IsTrue(r.TienePermiso);
            Assert.AreEqual(antes, LasSeries(), "El ensayo no escribe");
            Assert.AreEqual(0, Rastros("SeriesCambioAnio"));

            r = await servicio.Cambiar(2027, false, "Carlos").ConfigureAwait(false);
            Assert.AreEqual(aMano, LasSeries(), "Lo mismo que el UPDATE a mano");
            Assert.AreEqual("1NV 2700000 2700000;1RC 2700000 2700000;3GB 2700000 2700000;6AN 2700000 2700004;", LasSeries());
            Assert.AreEqual("2700004", r.Cambios.Single(c => c.Serie == "AN").ContadorNuevo);
            Assert.AreEqual(1, Rastros("SeriesCambioAnio"));

            // El repaso, con facturas ya hechas y una serie nueva de enero
            Sql("UPDATE dbo.Series SET Contador = '2700050' WHERE [Número] = 'NV'");
            Sql("INSERT INTO dbo.Series (Empresa, [Número], [Factura Inicial], Contador) VALUES ('1', 'FU', '2800000', '2800000')");
            string enEnero = LasSeries();
            r = await servicio.Cambiar(2027, false, "Carlos").ConfigureAwait(false);
            Assert.AreEqual(0, r.Cambios.Count);
            Assert.AreEqual(5, r.SeriesAlDia);
            Assert.AreEqual(enEnero, LasSeries());
            Assert.AreEqual(1, Rastros("SeriesCambioAnio"));
        }

        private async Task SeriesCambioDeAnio_FallaElRastro_NoCambiaNinguna()
        {
            SeriesDePrueba();
            string antes = LasSeries();
            Sql("CREATE TRIGGER trgPruebaRastroSeries ON dbo.Modificaciones AFTER INSERT AS THROW 50001, 'Fallo provocado', 1");
            try
            {
                bool fallo = false;
                try
                {
                    _ = await new NestoAPI.Infraestructure.Facturas.CambioAnio.ServicioCambioAnioSeries(Contexto).Cambiar(2027, false, "Carlos").ConfigureAwait(false);
                }
                catch (Exception)
                {
                    fallo = true;
                }
                Assert.IsTrue(fallo);
                Assert.AreEqual(antes, LasSeries());
            }
            finally
            {
                Sql("DROP TRIGGER trgPruebaRastroSeries");
            }
        }

        private async Task CodigosMaestros_LosDemasCampos_SusConsultasValen()
        {
            Sql("INSERT INTO dbo.Delegaciones VALUES ('1', 'ALG', 'Algete')");
            Sql("INSERT INTO dbo.TiposRuta VALUES ('1', 'P', 'Propia')");
            Sql("INSERT INTO dbo.TiposApunte VALUES ('3', 'Pago')");
            Sql("INSERT INTO dbo.Diarios VALUES ('1', '_Viejo', 'Anulado', -1)");
            Sql("INSERT INTO dbo.FormasVenta (Empresa, [Número], [Descripción]) VALUES ('1', 'DIR', 'Directa')");
            Sql("INSERT INTO dbo.FormasPago (Empresa, [Número], [Descripción]) VALUES ('1', 'EFC', 'Efectivo')");
            Sql("INSERT INTO dbo.Vendedores (Empresa, [Número], [Descripción], Estado) VALUES ('1', 'NV', 'Nueva Visión', -1)");
            Sql("INSERT INTO dbo.Rutas (Empresa, [Número], [Descripción]) VALUES ('1', 'AT', 'Agencia')");
            Sql("INSERT INTO dbo.[ParámetrosIVA] (Empresa, [IVA Producto], [IVA Cliente/Prov]) VALUES ('1', 'G21', 'G21'), ('1', 'G21', 'R52'), ('1', 'EX', 'G21')");

            var esperado = new Dictionary<string, string>
            {
                { "Delegacion", "ALG Algete" }, { "TipoRuta", "P Propia" }, { "TipoApunte", "3 Pago" }, { "Diario", "_Viejo Anulado (anulado)" },
                { "FormaVenta", "DIR Directa" }, { "FormaPago", "EFC Efectivo" }, { "Vendedor", "NV Nueva Visión" }, { "Ruta", "AT Agencia" },
                { "IvaProducto", "EX ;G21 " }, { "IvaClienteProveedor", "G21 ;R52 " }
            };
            foreach (KeyValuePair<string, string> caso in esperado)
            {
                List<NestoAPI.Infraestructure.Maestros.CodigoMaestroDTO> codigos = await Codigos(caso.Key).ConfigureAwait(false);
                Assert.AreEqual(caso.Value, string.Join(";", codigos.Select(c => $"{c.Codigo} {c.Descripcion}{(c.Anulado ? " (anulado)" : "")}")), caso.Key);
                Assert.IsTrue(codigos.All(c => c.DependeDe == null && c.Rellena == null), caso.Key);
            }
        }

        // ---- Producto 38139, reposición 81961 (30/12/26): la vuelta de una diferencia no mete en Ubicaciones lo que nunca se quitó ----

        /// <summary>
        /// El doble de prdExtrProducto no escribe en ExtractoProducto: el stock que se pone es el de DESPUÉS del movimiento (6: 5 en la
        /// empresa 1 y 1 en la espejo). Los dos huecos del caso, más lo que no cuenta (ya servido, otro almacén).
        /// </summary>
        private async Task<NestoAPI.Infraestructure.Reposiciones.ResultadoMovimientoStock> VueltaDel38139(int enElSegundoHueco, Action antesDeConfirmar = null)
        {
            Sql("INSERT INTO dbo.Almacenes (Empresa, [Número], ControlUbicaciones) VALUES ('1', 'ALG', 1)");
            Sql("INSERT INTO dbo.Productos (Empresa, [Número], Grupo, Ubicar) VALUES ('1', '38139', 'COS', 1)");
            Sql("INSERT INTO dbo.ExtractoProducto (Empresa, [Número], [Almacén], Cantidad) VALUES ('1', '38139', 'ALG', 5), ('3', '38139', 'ALG', 1), ('1', '38139', 'ALC', 9)");
            Sql("INSERT INTO dbo.Ubicaciones (Empresa, [Almacén], [Número], Cantidad, Estado, Pasillo, Fila, Columna, Usuario) VALUES " +
                "('1', 'ALG', '38139', 4, 0, '001', '002', '010', 'x'), ('3', 'ALG', '38139', @p0, 0, '006', '003', '001', 'x'), " +
                "('1', 'ALG', '38139', 8, -4, '001', '002', '010', 'x'), ('1', 'ALC', '38139', 9, 0, '001', '001', '001', 'x')", enElSegundoHueco);
            using (NVEntities db = Contexto())
            using (System.Data.Entity.DbContextTransaction transaccion = db.Database.BeginTransaction())
            {
                NestoAPI.Infraestructure.Reposiciones.ResultadoMovimientoStock r = await new NestoAPI.Infraestructure.Reposiciones.TransaccionDiferenciasReposicionSql(db)
                    .Mover(new NestoAPI.Infraestructure.Reposiciones.MovimientoStockDiferencia
                    {
                        Empresa = "1", Almacen = "ALG", Producto = "38139", Cantidad = 1, Traspaso = 81961, Texto = "Diferencia", Usuario = "NUEVAVISION\\Andre"
                    }).ConfigureAwait(false);
                antesDeConfirmar?.Invoke();
                transaccion.Commit();
                return r;
            }
        }

        private async Task DiferenciaReposicion_LaVueltaQueYaEstaEnSusHuecos_NoSeUbica()
        {
            NestoAPI.Infraestructure.Reposiciones.ResultadoMovimientoStock r = await VueltaDel38139(2).ConfigureAwait(false);

            Assert.AreEqual(1, r.UnidadesQueNoSeUbican, "Stock 6 y ubicaciones 6: ya cuadra");
            Assert.AreEqual(6, Contar("SELECT SUM(Cantidad) FROM dbo.Ubicaciones WHERE [Almacén] = 'ALG' AND Estado >= 0"));
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.PreExtrProducto"), "El stock sí se ha movido");
        }

        /// <summary>
        /// Carlos 30/12/26: ¿se puede descuadrar entre una operación y otra? Con el movimiento hecho y sin confirmar, otra conexión que
        /// quiera mover el mismo producto (stock u hueco) se queda esperando (aquí, 200 ms y error 1222).
        /// </summary>
        private async Task DiferenciaReposicion_HastaConfirmarNadieMueveEseProducto()
        {
            var esperando = new List<string>();
            _ = await VueltaDel38139(2, () =>
            {
                foreach (string otra in new[]
                {
                    "INSERT INTO dbo.ExtractoProducto (Empresa, [Número], [Almacén], Cantidad) VALUES ('3', '38139', 'ALG', -1)",
                    "INSERT INTO dbo.Ubicaciones (Empresa, [Almacén], [Número], Cantidad, Estado, Pasillo, Fila, Columna, Usuario) VALUES ('1', 'ALG', '38139', 1, 2, '', '', '', 'x')"
                })
                {
                    try
                    {
                        Sql("SET LOCK_TIMEOUT 200; " + otra);
                    }
                    catch (System.Data.SqlClient.SqlException ex) when (ex.Number == 1222)
                    {
                        esperando.Add(otra);
                    }
                }
            }).ConfigureAwait(false);

            Assert.AreEqual(2, esperando.Count, "Ni el stock ni las ubicaciones del producto se mueven hasta confirmar");
        }

        private async Task DiferenciaReposicion_SinTransaccion_NoSeMueveNada()
        {
            using (NVEntities db = Contexto())
            {
                InvalidOperationException error = null;
                try
                {
                    _ = await new NestoAPI.Infraestructure.Reposiciones.TransaccionDiferenciasReposicionSql(db)
                        .Mover(new NestoAPI.Infraestructure.Reposiciones.MovimientoStockDiferencia
                        {
                            Empresa = "1", Almacen = "ALG", Producto = "38139", Cantidad = 1, Traspaso = 81961, Texto = "Diferencia", Usuario = "x"
                        }).ConfigureAwait(false);
                }
                catch (InvalidOperationException ex)
                {
                    error = ex;
                }
                Assert.IsNotNull(error);
                Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.PreExtrProducto") + Contar("SELECT COUNT(*) FROM dbo.Ubicaciones"));
            }
        }

        private async Task DiferenciaReposicion_LaVueltaQueFaltaEnUbicaciones_QuedaPendienteDeUbicar()
        {
            NestoAPI.Infraestructure.Reposiciones.ResultadoMovimientoStock r = await VueltaDel38139(1).ConfigureAwait(false);

            Assert.AreEqual(0, r.UnidadesQueNoSeUbican);
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Ubicaciones WHERE [Almacén] = 'ALG' AND Estado = 2 AND Cantidad = 1"));
            Assert.AreEqual(6, Contar("SELECT SUM(Cantidad) FROM dbo.Ubicaciones WHERE [Almacén] = 'ALG' AND Estado >= 0"));
        }

        private async Task EnvioPerdido_YaRegistrado_409YNoSeCreaOtraNota()
        {
            PedidoPerdido();
            Sql("INSERT INTO dbo.EnviosAgenciaPerdidos (Envio, Empresa, Pedido, Cliente, Contacto, Agencia, Solucion, Estado, UsuarioRegistro) " +
                "VALUES (@p0, @p1, @p2, @p3, '0', 1, 'Reponer', 'Registrado', 'otra')", ENVIO_PERDIDO, EMPRESA, PEDIDO_PERDIDO, CLIENTE);

            NestoAPI.Infraestructure.Exceptions.NestoBusinessException error = null;
            try
            {
                _ = await RegistrarPerdido();
            }
            catch (NestoAPI.Infraestructure.Exceptions.NestoBusinessException ex)
            {
                error = ex;
            }

            Assert.IsNotNull(error);
            Assert.AreEqual(System.Net.HttpStatusCode.Conflict, error.StatusCode);
            Assert.AreEqual(CodigosEnvioPerdido.YA_REGISTRADO, error.Context?.ErrorCode);
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.CabPedidoVta WHERE [Número] <> @p0", PEDIDO_PERDIDO));
        }
    }
}
