using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Rapports;
using NestoAPI.Tests.Infraestructure;
using System;
using System.Data.SqlClient;
using System.Linq;
using System.Xml.Linq;

namespace NestoAPI.Tests.Infraestructure.Rapports
{
    /// <summary>
    /// Cobertura de cartera (Carlos 16/12/26): LA consulta (<see cref="LectorCoberturaCarteraSql.SQL_COBERTURA_CARTERA"/>) contra un SQL Server DE
    /// VERDAD (LocalDB; sin ella, Inconclusive), con Clientes, SeguimientoCliente y Vendedores creadas desde el SSDL del EDMX
    /// (<see cref="EsquemaDesdeSsdl"/>). Casos: ficha de otro vendedor, ficha en estado 5, rapport no contactado (1), dos contactos del mismo
    /// cliente, vendedor sin rapports, el general NV, vendedor de baja, otra empresa y los dos límites de la ventana.
    /// </summary>
    [TestClass]
    public class CoberturaCarteraLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";
        private static readonly string[] TABLAS = { "Clientes", "SeguimientoCliente", "Vendedores", "VendedoresClienteGrupoProducto" };
        private static readonly DateTime D = new DateTime(2026, 12, 15);

        private static string baseDatos;
        private static string motivoSinProbar;
        private static Exception errorAlPreparar;

        [ClassInitialize]
        public static void CrearBase(TestContext contextoPrueba)
        {
            try
            {
                baseDatos = "NestoApiTest_Cobertura_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se puede probar la consulta contra SQL de verdad: " + ex.Message;
                baseDatos = null;
                return;
            }
            try
            {
                XDocument ssdl = EsquemaDesdeSsdl.Leer();
                foreach (string tabla in TABLAS)
                {
                    Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
                }
                Ejecutar(baseDatos, @"
INSERT dbo.Vendedores (Empresa, [Número], Descripción, Estado, VendedorAnterior, Usuario) VALUES
 ('1', 'JE', 'Jesús', 0, '', 'x'),
 ('1', 'OT', 'Otro', 9, '', 'x'),
 ('1', 'IF', 'Peluquería', 4, '', 'x'),
 ('1', 'NV', 'General', 0, '', 'x'),
 ('1', 'BA', 'De baja', -1, '', 'x'),
 ('3', 'JE', 'Jesús', 0, '', 'x');
INSERT dbo.Clientes (Empresa, [Nº Cliente], Contacto, Nombre, Vendedor, Estado, Usuario) VALUES
 ('1', '100', '0', 'A', 'JE', 0, 'x'),
 ('1', '100', '1', 'A OTRO CONTACTO', 'JE', 9, 'x'),
 ('1', '101', '0', 'B', 'JE', 0, 'x'),
 ('1', '102', '0', 'C ESTADO 5', 'JE', 5, 'x'),
 ('1', '103', '0', 'D FUERA DE VENTANA', 'JE', 0, 'x'),
 ('1', '200', '0', 'DE OTRO', 'OT', 0, 'x'),
 ('1', '300', '0', 'DEL GENERAL', 'NV', 0, 'x'),
 ('1', '400', '0', 'DE BAJA', 'BA', 0, 'x'),
 ('1', '500', '0', 'SIN FICHA DE VENDEDOR', 'ZZ', 0, 'x'),
 ('1', '700', '0', 'PELUQUERÍA CONTACTADA', 'NV', 11, 'x'),
 ('1', '701', '0', 'PELUQUERÍA SIN CONTACTAR', 'NV', 5, 'x'),
 ('1', '702', '0', 'PELUQUERÍA EN ESTADO 11', 'NV', 5, 'x'),
 ('1', '703', '0', 'ANULADA', 'NV', -1, 'x'),
 ('1', '704', '0', 'POR LOS DOS SITIOS', 'IF', 0, 'x'),
 ('3', '600', '0', 'OTRA EMPRESA', 'JE', 0, 'x');
INSERT dbo.VendedoresClienteGrupoProducto (Empresa, Cliente, Contacto, GrupoProducto, Vendedor, Estado, Usuario, FechaModificacion) VALUES
 ('1', '700', '0', 'PEL', 'IF', 0, 'x', '2026-01-01'),
 ('1', '701', '0', 'PEL', 'IF', 9, 'x', '2026-01-01'),
 ('1', '702', '0', 'PEL', 'IF', 11, 'x', '2026-01-01'),
 ('1', '703', '0', 'PEL', 'IF', 0, 'x', '2026-01-01'),
 ('1', '704', '0', 'PEL', 'IF', 0, 'x', '2026-01-01'),
 ('1', '101', '0', 'PEL', 'NV', 0, 'x', '2026-01-01');
INSERT dbo.SeguimientoCliente (Empresa, [Número], Contacto, Fecha, Tipo, Vendedor, Estado, Usuario) VALUES
 ('1', '100', '0', '2026-12-01T10:00:00', 'V', 'JE', 0, 'x'),
 ('1', '100', '0', '2026-12-02T10:00:00', 'T', 'JE', 0, 'x'),
 ('1', '100', '1', '2026-12-03T10:00:00', 'T', 'JE', 0, 'x'),
 ('1', '101', '0', '2026-12-04T10:00:00', 'T', 'JE', 1, 'x'),
 ('1', '101', '0', '2026-11-16T00:00:00', 'T', 'JE', 0, 'x'),
 ('1', '102', '0', '2026-12-05T10:00:00', 'V', 'JE', 0, 'x'),
 ('1', '103', '0', '2026-12-16T00:00:00', 'V', 'JE', 0, 'x'),
 ('1', '103', '0', '2026-11-15T23:59:00', 'V', 'JE', 0, 'x'),
 ('1', '200', '0', '2026-12-06T10:00:00', 'V', 'JE', 0, 'x'),
 ('1', '300', '0', '2026-12-07T10:00:00', 'V', 'NV', 0, 'x'),
 ('1', '400', '0', '2026-12-08T10:00:00', 'V', 'BA', 0, 'x'),
 ('1', '700', '0', '2026-12-09T10:00:00', 'V', 'IF', 0, 'x'),
 ('1', '702', '0', '2026-12-09T10:00:00', 'V', 'IF', 0, 'x'),
 ('1', '703', '0', '2026-12-09T10:00:00', 'V', 'IF', 0, 'x'),
 ('1', '704', '0', '2026-12-09T10:00:00', 'V', 'IF', 0, 'x'),
 ('3', '600', '0', '2026-12-09T10:00:00', 'V', 'JE', 0, 'x');");
            }
            catch (Exception ex)
            {
                // Con LocalDB, un fallo al preparar los datos es un fallo del test, no «sin probar»
                errorAlPreparar = ex;
            }
        }

        [ClassCleanup]
        public static void BorrarBase()
        {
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

        private static LecturaCoberturaCartera Leer()
        {
            if (baseDatos == null)
            {
                Assert.Inconclusive(motivoSinProbar ?? "Sin LocalDB.");
            }
            if (errorAlPreparar != null)
            {
                Assert.Fail("No se han podido preparar los datos: " + errorAlPreparar.Message);
            }
            var lector = new LectorCoberturaCarteraSql(SERVIDOR + ";Initial Catalog=" + baseDatos, () => new DateTime(2026, 12, 16, 7, 0, 0));
            return lector.Leer("1", D);
        }

        // ----- Sugerencia 1776: la lista de fichas sin contactar CUADRA con la cobertura (Carlos 23/12/26) -----

        [TestMethod]
        public void FichasSinContactar_SonLaCarteraMenosLasContactadasDeCadaVendedor_ConSusIntentos()
        {
            LecturaCoberturaCartera cobertura = Leer();
            var lector = new LectorFichasSinContactarSql(SERVIDOR + ";Initial Catalog=" + baseDatos);

            var todas = lector.Leer("1", D, null);

            foreach (CoberturaCarteraVendedor v in cobertura.Vendedores)
            {
                Assert.AreEqual(v.Cartera - v.Contactadas, todas.Count(f => f.Vendedor == v.Vendedor), "No cuadra con la cobertura de " + v.Vendedor);
            }
            Assert.AreEqual(cobertura.Vendedores.Sum(v => v.Cartera - v.Contactadas), todas.Count, "ni el general, ni los de baja, ni otra empresa");

            // JE: solo la 103 (sus contactos caen justo fuera de la ventana). Dos llamadas «no contactado» en la ventana no la sacan de la
            // lista (ni cambian la cobertura): se cuentan como intentos.
            Ejecutar(baseDatos, @"INSERT dbo.SeguimientoCliente (Empresa, [Número], Contacto, Fecha, Tipo, Vendedor, Estado, Usuario) VALUES
 ('1', '103', '0', '2026-12-10T10:00:00', 'T', 'JE', 1, 'prueba1776'),
 ('1', '103', '0', '2026-12-11T10:00:00', 'T', 'JE', 1, 'prueba1776'),
 ('1', '103', '0', '2026-12-12T10:00:00', 'T', 'OT', 1, 'prueba1776')");
            try
            {
                var deJesus = lector.Leer("1", D, new System.Collections.Generic.List<string> { "je" });
                var ficha = deJesus.Single();
                Assert.AreEqual("103", ficha.Cliente);
                Assert.AreEqual("D FUERA DE VENTANA", ficha.Nombre);
                Assert.AreEqual(2, ficha.IntentosSinContactar, "solo los de ese vendedor en la ventana");
                Assert.AreEqual(new DateTime(2026, 12, 12, 10, 0, 0), ficha.UltimoIntento, "el último intento, de cualquiera");
                Assert.AreEqual(new DateTime(2026, 12, 16), ficha.UltimoContacto);
                Assert.AreEqual(1, Leer().De("JE").Cartera - Leer().De("JE").Contactadas, "la cobertura no cambia con las llamadas sin contactar");
            }
            finally
            {
                Ejecutar(baseDatos, "DELETE dbo.SeguimientoCliente WHERE Usuario = 'prueba1776'");
            }

            Assert.AreEqual(0, lector.Leer("1", D, new System.Collections.Generic.List<string>()).Count, "sin vendedores, nada (no «todos»)");
        }

        [TestMethod]
        public void Consulta_UnaFilaPorVendedorConCartera_SinElGeneralNiLosDeBajaNiLosSinFicha()
        {
            LecturaCoberturaCartera lectura = Leer();

            CollectionAssert.AreEqual(new[] { "IF", "JE", "OT" }, lectura.Vendedores.Select(v => v.Vendedor).ToList());
            Assert.AreEqual(new DateTime(2026, 12, 16, 7, 0, 0), lectura.LeidaEl);
        }

        [TestMethod]
        public void Consulta_CarteraEstados0y9_ContactadasDistintasSuyasEnLaVentana()
        {
            CoberturaCarteraVendedor je = Leer().De("JE");

            // Cartera: 100/0 (estado 0), 100/1 (estado 9), 101/0 y 103/0; la 102 (estado 5) y la de la empresa 3 no
            Assert.AreEqual(4, je.Cartera);
            // Contactadas: 100/0 (dos rapports, una ficha), 100/1 (otro contacto del mismo cliente) y 101/0 (el del primer instante de la
            // ventana; su no contactado no cuenta). La 103 tiene rapports justo fuera (15/11 23:59 y 16/12 00:00); 102 y 200 no son de su cartera.
            Assert.AreEqual(3, je.Contactadas);
            Assert.AreEqual("3 de 4 (75 %)", je.Texto);
        }

        // Carlos 17/12/26: Israel no es el vendedor de la ficha, sino el de peluquería (VendedoresClienteGrupoProducto), y salía «0 de 1»
        [TestMethod]
        public void Consulta_VendedorDePeluqueria_SuCarteraEsLaDelGrupo_ConElEstadoDelGrupo()
        {
            CoberturaCarteraVendedor israel = Leer().De("IF");

            // 700 (la ficha está en 11, pero su fila de peluquería en 0), 701 y 704 (por los dos sitios: una vez). La 702 (fila en 11) y la 703
            // (ficha anulada) no son cartera, aunque tengan rapport.
            Assert.AreEqual(3, israel.Cartera);
            Assert.AreEqual(2, israel.Contactadas);
        }

        [TestMethod]
        public void Consulta_VendedorSinRapports_SaleConCero_yElRapportDeOtroNoLeCuenta()
        {
            CoberturaCarteraVendedor ot = Leer().De("OT");

            Assert.AreEqual(1, ot.Cartera);
            Assert.AreEqual(0, ot.Contactadas);
            Assert.AreEqual("0 de 1 (0 %)", ot.Texto);
        }
    }
}
