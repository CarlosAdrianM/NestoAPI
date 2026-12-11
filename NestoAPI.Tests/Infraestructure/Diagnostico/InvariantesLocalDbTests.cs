using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Diagnostico.Invariantes;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Tests.Infraestructure.Diagnostico
{
    /// <summary>
    /// Incidencia 1629 (11/12/26): consultas del catálogo de invariantes ejecutadas contra un SQL Server DE VERDAD (LocalDB; sin ella,
    /// Inconclusive), con las tablas del EDMX creadas desde su SSDL (<see cref="EsquemaDesdeSsdl"/>): que la consulta compila con los nombres
    /// reales de las columnas y que coge lo que tiene que coger y nada más. Solo ADO.NET (sin EF).
    /// </summary>
    [TestClass]
    public class InvariantesLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";
        private static readonly DateTime AHORA = new DateTime(2026, 12, 11, 0, 50, 0);

        private static string baseDatos;
        private static string motivoSinProbar;

        [ClassInitialize]
        public static void CrearBase(TestContext contexto)
        {
            try
            {
                baseDatos = "NestoApiTest_Invariantes_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
                System.Xml.Linq.XDocument ssdl = EsquemaDesdeSsdl.Leer();
                foreach (string tabla in new[] { "CabFacturaVta", "LinPedidoVta", "LinFacturaVtaRectificacion" })
                {
                    Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
                }
                // Fuera del EDMX: la de Scripts/Issue87_RectificativaPendiente.sql
                Ejecutar(baseDatos, @"CREATE TABLE dbo.RectificativaPendiente (Empresa char(3) NOT NULL, NumeroPedido int NOT NULL, NumeroLinea int NOT NULL,
                    FacturaOriginalNumero varchar(20) NOT NULL, FacturaOriginalLinea int NOT NULL, CantidadRectificada decimal(18, 6) NOT NULL,
                    FechaCreacion datetime NOT NULL DEFAULT (GETDATE()), CONSTRAINT PK_RectificativaPendiente PRIMARY KEY (Empresa, NumeroPedido, NumeroLinea))");
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se pueden probar las consultas contra SQL de verdad: " + ex.Message;
                baseDatos = null;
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
            using (var comando = new SqlCommand(sql, conexion))
            {
                conexion.Open();
                _ = comando.ExecuteNonQuery();
            }
        }

        private static List<(int Total, string Referencia, string Detalle)> Medir(string clave)
        {
            Invariante i = CatalogoInvariantes.Crear().Single(x => x.Clave == clave);
            var filas = new List<(int, string, string)>();
            using (var conexion = new SqlConnection(SERVIDOR + ";Initial Catalog=" + baseDatos))
            using (var comando = new SqlCommand(i.Sql, conexion))
            {
                _ = comando.Parameters.AddWithValue("@Desde", i.Desde);
                _ = comando.Parameters.AddWithValue("@Ahora", AHORA);
                _ = comando.Parameters.AddWithValue("@Tope", 20);
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        filas.Add((r.GetInt32(0), r.GetString(1), r.GetString(2)));
                    }
                }
            }
            return filas;
        }

        [TestMethod]
        public void RectificativaPendienteSinVincular_SoloLasLineasFacturadasDesdeElArranque()
        {
            if (motivoSinProbar != null)
            {
                Assert.Inconclusive(motivoSinProbar);
            }
            Ejecutar(baseDatos, @"
INSERT INTO dbo.CabFacturaVta (Empresa, [Número], Fecha, [Fecha Modificación]) VALUES
    ('1', 'NV2600100', '20261210', '20261210 10:00'),
    ('1', 'NV2600050', '20261120', '20261120 10:00');
SET IDENTITY_INSERT dbo.LinPedidoVta ON;
INSERT INTO dbo.LinPedidoVta (Empresa, [Número], [Nº Orden], Estado, [Nº Factura]) VALUES
    ('1', 900, 1, 4, 'NV2600100'),
    ('1', 900, 2, 4, 'NV2600100'),
    ('1', 901, 1, -1, NULL),
    ('1', 902, 1, 4, 'NV2600050');
SET IDENTITY_INSERT dbo.LinPedidoVta OFF;
INSERT INTO dbo.RectificativaPendiente (Empresa, NumeroPedido, NumeroLinea, FacturaOriginalNumero, FacturaOriginalLinea, CantidadRectificada) VALUES
    ('1', 900, 1, 'NV2500777', 3, 1),
    ('1', 900, 2, 'NV2500777', 4, 2),
    ('1', 901, 1, 'NV2500777', 5, 1),
    ('1', 902, 1, 'NV2500777', 6, 1);
INSERT INTO dbo.LinFacturaVtaRectificacion (Empresa, NumeroFactura, NumeroLinea, FacturaOriginalNumero, FacturaOriginalLinea, CantidadRectificada)
    VALUES ('1', 'NV2600100', 2, 'NV2500777', 4, 2);");

            List<(int Total, string Referencia, string Detalle)> filas = Medir("rectificativa-pendiente-sin-vincular");

            CollectionAssert.AreEquivalent(new[] { "1|900|1", "1|900|2" }, filas.Select(f => f.Referencia).ToList(),
                "Ni la línea sin facturar (901) ni la facturada antes del arranque (902)");
            Assert.IsTrue(filas.All(f => f.Total == 2));
            string sinVincular = filas.Single(f => f.Referencia == "1|900|1").Detalle;
            Assert.AreEqual("Pedido 900, línea 1: facturada en la NV2600100 del 10/12/2026 y sin vincular a la NV2500777 (línea 3)", sinVincular);
            StringAssert.EndsWith(filas.Single(f => f.Referencia == "1|900|2").Detalle, "(la vinculación sí está: falta borrar la pendiente)");
        }
    }
}
