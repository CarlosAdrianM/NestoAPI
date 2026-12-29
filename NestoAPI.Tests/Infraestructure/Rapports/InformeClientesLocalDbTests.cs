using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Rapports;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Xml.Linq;

namespace NestoAPI.Tests.Infraestructure.Rapports
{
    /// <summary>
    /// Sugerencia 1795: las consultas del informe completo de clientes contra un SQL Server DE VERDAD (LocalDB; sin ella, Inconclusive), con las
    /// tablas creadas desde el SSDL. Comprueba que cada cifra sale una vez y que la suma cuadra con lo que hay en las tablas.
    /// </summary>
    [TestClass]
    public class InformeClientesLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";
        private static readonly string[] TABLAS = { "Clientes", "SeguimientoCliente", "Vendedores", "VendedoresClienteGrupoProducto", "Familias",
            "CabFacturaVta", "CabAlbaránVta", "CabPedidoVta", "LinPedidoVta" };
        private static readonly DateTime HOY = new DateTime(2026, 12, 29);
        private static readonly DateTime DESDE = new DateTime(2026, 1, 1);

        private static string baseDatos;
        private static string motivoSinProbar;
        private static Exception errorAlPreparar;

        [ClassInitialize]
        public static void CrearBase(TestContext contextoPrueba)
        {
            try
            {
                baseDatos = "NestoApiTest_Informe_" + Guid.NewGuid().ToString("N").Substring(0, 8);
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
                // Fuera del EDMX: la columna de Scripts/Issue716_DatosParaModelos.sql y la vista de las comisiones
                Ejecutar(baseDatos, "ALTER TABLE dbo.Clientes ADD FechaAlta datetime NULL");
                Ejecutar(baseDatos, "CREATE VIEW dbo.vstLinPedidoVtaComisiones AS SELECT [Nº Orden], Familia, Grupo FROM dbo.LinPedidoVta");
                Ejecutar(baseDatos, @"
INSERT dbo.Vendedores (Empresa, [Número], Descripción, Estado, VendedorAnterior, Usuario) VALUES
 ('1', 'JE', 'Jesús', 0, '', 'x'), ('1', 'IF', 'Israel', 4, '', 'x'), ('1', 'OT', 'Teléfono', 9, '', 'x'), ('1', 'NV', 'General', 0, '', 'x'),
 ('1', 'BA', 'De baja', -1, '', 'x');
INSERT dbo.Familias (Empresa, [Número], [Descripción], Usuario) VALUES ('1', 'Eva', 'Eva Visnú', 'x'), ('1', 'Kach', 'Kach', 'x'), ('1', 'UnionLaser', 'Unión Láser', 'x');
INSERT dbo.Clientes (Empresa, [Nº Cliente], Contacto, ClientePrincipal, Nombre, Vendedor, Estado, CodPostal, FechaAlta, Usuario) VALUES
 ('1', '100', '0', 1, 'A', 'JE', 0, '08001', '2019-03-04', 'x'),
 ('1', '100', '1', 0, 'A DOS', 'JE', -1, '28001', NULL, 'x'),
 ('1', '200', '0', 1, 'DE TELÉFONO', 'OT', 9, NULL, NULL, 'x'),
 ('1', '300', '0', 1, 'DE TELÉFONO CON ISRAEL', 'OT', 9, NULL, NULL, 'x'),
 ('3', '100', '0', 1, 'EN LA 3', 'JE', 0, NULL, NULL, 'x');
INSERT dbo.VendedoresClienteGrupoProducto (Empresa, Cliente, Contacto, GrupoProducto, Vendedor, Estado, Usuario, FechaModificacion) VALUES
 ('1', '100', '0', 'PEL', 'IF', 0, 'x', '2026-01-01'), ('1', '300', '0', 'PEL', 'IF', 0, 'x', '2026-01-01');
INSERT dbo.SeguimientoCliente (Empresa, [Número], Contacto, Fecha, Tipo, Vendedor, Estado, Comentarios, Usuario) VALUES
 ('1', '100', '0', '2026-01-01T00:00:00', 'V', 'JE', 0, N'Hablado', 'x'),
 ('1', '100', '0', '2026-12-29T23:00:00', 'T', 'JE', 0, N'  ' + NCHAR(13) + NCHAR(10), 'x'),
 ('1', '100', '0', '2026-06-01T10:00:00', 'W', 'JE', 0, NULL, 'x'),
 ('1', '100', '0', '2026-06-02T10:00:00', 'T', 'JE', 1, N'No lo coge', 'x'),
 ('1', '100', '0', '2026-06-03T10:00:00', 'V', 'IF', 0, N'Tintes', 'x'),
 ('1', '100', '0', '2026-06-04T10:00:00', 'V', 'JE', -1, N'Anulado', 'x'),
 ('1', '100', '0', '2025-12-31T23:59:00', 'V', 'JE', 0, N'Antes', 'x'),
 ('1', '200', '0', '2026-06-05T10:00:00', 'T', 'OT', 0, N'De otra cartera', 'x');");
                Factura("1", "NV1", "2026-03-01", "100", "1");
                Linea("1", 10, "100", "0", "COS", "Eva", 100m, 4, "NV1");
                Linea("1", 10, "100", "0", "PEL", "Kach", 40m, 4, "NV1");
                Linea("1", 10, "100", "1", "PEL", "Kach", 5m, 4, "NV1");
                Linea("1", 10, "100", "0", null, null, 6m, 4, "NV1"); // portes: no es venta
                Factura("3", "GB1", "2026-03-02", "100", "1");
                Linea("3", 10, "100", "0", "APA", "UnionLaser", 1000m, 4, "GB1");
                Factura("3", "GB2", "2026-03-02", "100", "3"); // de la 3 y con origen 3: el resumen de ventas no la cuenta
                Linea("3", 11, "100", "0", "COS", "Eva", 7777m, 4, "GB2");
                Factura("1", "NV0", "2024-05-01", "100", "1");
                Linea("1", 5, "100", "0", "COS", "Eva", 24m, 4, "NV0");
                Factura("1", "NV2", "2026-03-01", "300", "1");
                Linea("1", 12, "300", "0", "PEL", "Kach", 8m, 4, "NV2");
                Linea("1", 12, "300", "0", "COS", "Eva", 9m, 4, "NV2");
                Albaran(50, "2026-12-01", "100", "FDM");
                Linea("1", 13, "100", "0", "COS", "Eva", 3m, 2, null, 50);
                Albaran(51, "2026-12-01", "100", "NRM"); // no es de fin de mes: todavía no es venta
                Linea("1", 14, "100", "0", "COS", "Eva", 500m, 2, null, 51);
                Pedido("1", 10, "2026-02-28", "100", 0, null);
                Pedido("3", 10, "2026-02-28", "100", 0, null, "1"); // la parte traspasada del mismo pedido
                Pedido("1", 13, "2026-11-30", "100", 0, null);
                Pedido("1", 14, "2026-11-30", "100", 1, null); // nota de entrega
                Pedido("1", 15, "2026-11-30", "100", 0, "R1");
                Linea("1", 15, "100", "0", "COS", "Eva", 70m, 1, null);
                Pedido("1", 16, "2026-11-30", "100", 0, null);
                Linea("1", 16, "100", "0", "COS", "Eva", 70m, -3, null); // presupuesto
            }
            catch (Exception ex)
            {
                errorAlPreparar = ex;
            }
        }

        private static int orden;

        private static void Factura(string empresa, string numero, string fecha, string cliente, string origen)
            => Insertar("CabFacturaVta", new Dictionary<string, object> { ["Empresa"] = empresa, ["Número"] = numero, ["Fecha"] = DateTime.Parse(fecha),
                ["Nº Cliente"] = cliente, ["Contacto"] = "0", ["Origen"] = origen });

        private static void Albaran(int numero, string fecha, string cliente, string periodo)
            => Insertar("CabAlbaránVta", new Dictionary<string, object> { ["Empresa"] = "1", ["Número"] = numero, ["Fecha"] = DateTime.Parse(fecha),
                ["Nº Cliente"] = cliente, ["Contacto"] = "0", ["PeriodoFacturación"] = periodo });

        private static void Pedido(string empresa, int numero, string fecha, string cliente, int nota, string rectificativa, string origen = null)
            => Insertar("CabPedidoVta", new Dictionary<string, object> { ["Empresa"] = empresa, ["Número"] = numero, ["Fecha"] = DateTime.Parse(fecha),
                ["Nº Cliente"] = cliente, ["Contacto"] = "0", ["NotaEntrega"] = nota, ["TipoRectificativa"] = rectificativa, ["Origen"] = origen ?? empresa });

        private static void Linea(string empresa, int pedido, string cliente, string contacto, string grupo, string familia, decimal importe, int estado,
            string factura, int? albaran = null)
            => Insertar("LinPedidoVta", new Dictionary<string, object> { ["Empresa"] = empresa, ["Número"] = pedido, ["Nº Orden"] = ++orden,
                ["Nº Cliente"] = cliente, ["Contacto"] = contacto, ["Grupo"] = grupo, ["Familia"] = familia, ["Base Imponible"] = importe,
                ["Estado"] = estado, ["Nº Factura"] = factura, ["Nº Albarán"] = albaran, ["Cantidad"] = 1, ["TipoLinea"] = 1 });

        /// <summary>Rellena las demás columnas obligatorias con un valor cualquiera (cero o vacío) mirando la tabla.</summary>
        private static void Insertar(string tabla, Dictionary<string, object> valores)
        {
            using (var conexion = new SqlConnection(SERVIDOR + ";Initial Catalog=" + baseDatos))
            {
                conexion.Open();
                var columnas = new Dictionary<string, object>(valores);
                using (var comando = new SqlCommand(@"SELECT c.name, t.name, c.is_nullable, c.is_identity FROM sys.columns c
 INNER JOIN sys.types t ON t.user_type_id = c.user_type_id WHERE c.object_id = OBJECT_ID(@t)", conexion))
                {
                    _ = comando.Parameters.AddWithValue("@t", "dbo.[" + tabla + "]");
                    using (SqlDataReader r = comando.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            string nombre = r.GetString(0), tipo = r.GetString(1);
                            if (r.GetBoolean(3))
                            {
                                _ = columnas.Remove(nombre);
                            }
                            else if (!r.GetBoolean(2) && tipo != "timestamp" && !columnas.ContainsKey(nombre))
                            {
                                columnas[nombre] = tipo.Contains("date") ? new DateTime(2026, 1, 1) : tipo.Contains("char") ? "" : (object)0;
                            }
                        }
                    }
                }
                List<KeyValuePair<string, object>> lista = columnas.ToList();
                using (var comando = new SqlCommand($"INSERT dbo.[{tabla}] ({string.Join(", ", lista.Select(c => $"[{c.Key}]"))}) VALUES ("
                    + string.Join(", ", lista.Select((c, n) => "@p" + n)) + ")", conexion))
                {
                    for (int n = 0; n < lista.Count; n++)
                    {
                        _ = comando.Parameters.AddWithValue("@p" + n, lista[n].Value ?? DBNull.Value);
                    }
                    _ = comando.ExecuteNonQuery();
                }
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

        private static InformeClientes Informe(List<string> vendedores)
        {
            if (baseDatos == null)
            {
                Assert.Inconclusive(motivoSinProbar ?? "Sin LocalDB.");
            }
            if (errorAlPreparar != null)
            {
                Assert.Fail("No se han podido preparar los datos: " + errorAlPreparar);
            }
            DatosInformeClientes datos = new LectorInformeClientesSql(SERVIDOR + ";Initial Catalog=" + baseDatos).Leer(vendedores, DESDE, HOY, HOY);
            return ReglaInformeClientes.Construir(datos, DESDE, HOY, HOY);
        }

        private static FilaInformeClientes De(InformeClientes informe, string vendedor, string cliente, string contacto = "0")
            => informe.Filas.Single(f => f.Vendedor == vendedor && f.Cliente == cliente && f.Contacto == contacto);

        [TestMethod]
        public void Todos_LosDeCalleEIsrael_UnaFilaPorContactoYVendedor()
        {
            InformeClientes informe = Informe(null);

            CollectionAssert.AreEqual(new[] { "IF 100/0", "IF 300/0", "JE 100/0", "JE 100/1" },
                informe.Filas.Select(f => $"{f.Vendedor} {f.Cliente}/{f.Contacto}").ToList());
            Assert.AreEqual("08001", De(informe, "JE", "100").CodigoPostal);
            Assert.AreEqual(new DateTime(2019, 3, 4), De(informe, "JE", "100").FechaAlta);
        }

        [TestMethod]
        public void Ventas_LasDelResumenDeVentas_CadaUnaEnSuFila()
        {
            InformeClientes informe = Informe(null);
            FilaInformeClientes je = De(informe, "JE", "100"), israel = De(informe, "IF", "100");

            Assert.AreEqual(103m, je.VentasFamilia["Eva"], "factura y albarán de fin de mes; ni la de origen 3 ni el albarán normal");
            Assert.AreEqual(1000m, je.VentaUnionLaser);
            Assert.AreEqual(103m, je.VentaCosmetica);
            Assert.AreEqual(40m, israel.VentasFamilia["Kach"]);
            Assert.AreEqual(5m, De(informe, "JE", "100", "1").VentasFamilia["Kach"]);
            Assert.AreEqual(8m, De(informe, "IF", "300").VentasFamilia.Values.Sum(), "en la ficha de otro, solo su peluquería");
            CollectionAssert.AreEqual(new[] { 0m, 24m, 0m, 1103m }, je.VentasAnuales);
            Assert.AreEqual(1148m, informe.Filas.Where(f => f.Cliente == "100").Sum(f => f.VentasAnuales[3]), "cuadra con la venta de 2026 del 100");
            CollectionAssert.AreEqual(new[] { "Eva Visnú", "Kach", "Unión Láser" }, informe.Familias.Select(f => f.Value).ToList());
        }

        [TestMethod]
        public void Rapports_DelPeriodoConLosDosDiasExtremos()
        {
            InformeClientes informe = Informe(null);
            FilaInformeClientes je = De(informe, "JE", "100");

            Assert.AreEqual(1, je.Visitas);
            Assert.AreEqual(3, je.Llamadas);
            Assert.AreEqual(new DateTime(2026, 12, 29, 23, 0, 0), je.UltimaLlamada);
            Assert.AreEqual(1, je.ContactosEfectivos, "los espacios y saltos de línea no son un comentario");
            Assert.AreEqual(1, De(informe, "IF", "100").Visitas);
        }

        [TestMethod]
        public void Pedidos_SinNotasNiRectificativasNiPresupuestos_YElTraspasadoUnaVez()
        {
            InformeClientes informe = Informe(null);
            FilaInformeClientes je = De(informe, "JE", "100");

            Assert.AreEqual(2, je.Pedidos, "el 10 (en la 1 y en la 3) y el 13");
            Assert.AreEqual(1103m, je.ImportePedidos);
            Assert.AreEqual(0, De(informe, "IF", "100").Pedidos, "el pedido compartido se cuenta donde más lleva");
            Assert.AreEqual(40m, De(informe, "IF", "100").ImportePedidos);
            Assert.AreEqual(1148m, informe.Filas.Where(f => f.Cliente == "100").Sum(f => f.ImportePedidos));
        }

        [TestMethod]
        public void UnVendedor_SoloLoSuyo_YSinVendedoresNada()
        {
            InformeClientes deIsrael = Informe(new List<string> { "IF" });

            Assert.IsTrue(deIsrael.Filas.All(f => f.Vendedor == "IF"));
            Assert.AreEqual(48m, deIsrael.Filas.Sum(f => f.VentasAnuales[3]));
            Assert.AreEqual(0, Informe(new List<string>()).Filas.Count);
        }
    }
}
