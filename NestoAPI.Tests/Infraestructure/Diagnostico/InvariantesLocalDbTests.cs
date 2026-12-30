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
                foreach (string tabla in new[] { "CabFacturaVta", "LinPedidoVta", "LinFacturaVtaRectificacion", "CabPedidoVta", "Prepagos", "PagosTPV", "ExtractoCliente", "Contabilidad", "Inmovilizados" })
                {
                    Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
                }
                // Fuera del EDMX: el pedido guardado en el enlace (Scripts/Issue849_PagosTPV_Pedido.sql)
                Ejecutar(baseDatos, "ALTER TABLE dbo.PagosTPV ADD EmpresaPedido nvarchar(2) NULL, Pedido int NULL");
                // Fuera del EDMX: el aparato en la ficha del inmovilizado (Scripts/Issue913b)
                Ejecutar(baseDatos, "ALTER TABLE dbo.Inmovilizados ADD Producto char(15) NULL, NumeroSerie varchar(30) NULL");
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

        // 30/12/26 (CV2600877): la factura sin nombre que se apartó con «No declarar» ya está decidida y no sale cada noche
        [TestMethod]
        public void FacturaSinDatosFiscales_LaApartadaConNoDeclararNoSale_LaOtraSi()
        {
            if (motivoSinProbar != null)
            {
                Assert.Inconclusive(motivoSinProbar);
            }
            Ejecutar(baseDatos, @"
INSERT INTO dbo.CabFacturaVta (Empresa, [Número], Fecha, [Fecha Modificación], NombreFiscal, CifNif, VerifactuEstado) VALUES
    ('1', 'CV2600877', '20261210', '20261210 10:00', NULL, '44148510X', 'DescartadaPreObligatoria'),
    ('1', 'CV2600878', '20261210', '20261210 10:00', NULL, '44148510X', 'SinDatosFiscales'),
    ('1', 'CV2600879', '20261210', '20261210 10:00', NULL, '44148510X', NULL),
    ('1', 'CV2600880', '20261210', '20261210 10:00', 'Nombre', '44148510X', NULL);");

            List<(int Total, string Referencia, string Detalle)> filas = Medir("factura-sin-datos-fiscales");

            CollectionAssert.AreEquivalent(new[] { "1|CV2600878", "1|CV2600879" }, filas.Select(f => f.Referencia).ToList());
        }

        // NestoAPI#913 (30/12/26): los inmovilizados 1822 y 1828, y la serie en la columna de uno y en el texto del otro
        [TestMethod]
        public void InmovilizadoSerieRepetida_PorTextoYPorColumna()
        {
            if (motivoSinProbar != null)
            {
                Assert.Inconclusive(motivoSinProbar);
            }
            Ejecutar(baseDatos, @"
INSERT INTO dbo.Inmovilizados (Empresa, [Número], [Descripción], Estado, Producto, NumeroSerie) VALUES
    ('1', '1822', 'DEPILADOR ELÉCTRICO DEPIBLEND ref.40252 n/s 101266', 0, NULL, NULL),
    ('1', '1828', 'DEPILADOR ELÉCTRICO DEPIBLEND ref.40252 n/s 101266', 0, NULL, NULL),
    ('3', '1829', 'DEPILADOR ELÉCTRICO DEPIBLEND ref.40252 n/s 101266', 0, NULL, NULL),
    ('1', '1700', 'DEPILADOR ELÉCTRICO DEPIBLEND ref.40252 n/s 101266', -1, NULL, NULL),
    ('1', '1701', 'OTRO APARATO ref.99999 n/s 101266', 0, NULL, NULL),
    ('1', '1702', 'Camilla', 0, '44276', 'SHE-1'),
    ('1', '1703', 'Camilla ref. 44276 n/s she-1', 0, NULL, NULL),
    ('1', '1704', 'Camilla ref.44276 n/s SHE-2', 0, NULL, NULL),
    ('1', '1705', 'Mesa de oficina', 0, NULL, NULL),
    ('1', '1706', 'Mesa de oficina', 0, NULL, NULL);");

            List<(int Total, string Referencia, string Detalle)> filas = Medir("inmovilizado-serie-repetida");

            CollectionAssert.AreEqual(new[] { "1|1702|1703", "1|1822|1828" }, filas.Select(f => f.Referencia).ToList());
            Assert.AreEqual("Inmovilizados 1822 y 1828 (empresa 1): producto 40252, serie 101266", filas[1].Detalle);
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

        /// <summary>
        /// Carlos 14/12/26: «pedido-vacio-con-cobro» ya no saca el enlace cobrado cuyo apunte «Pago TPV» está liquidado (TipoApunte 3, Nº Documento
        /// = los 10 últimos de la orden, ImportePdte 0) ni el que es un prepago (en otro pedido: siguió a las líneas). Con pendiente sale y lo
        /// dice; sin apunte ni prepago, «sin contabilizar». El prepago sin facturar de una cabecera vacía sigue saliendo como siempre.
        /// </summary>
        [TestMethod]
        public void PedidoVacioConCobro_ElEnlaceLiquidadoNoSale_ConPendienteYSinContabilizarSi()
        {
            if (motivoSinProbar != null)
            {
                Assert.Inconclusive(motivoSinProbar);
            }
            Ejecutar(baseDatos, @"
INSERT INTO dbo.CabPedidoVta (Empresa, [Número], [Nº Cliente], Contacto, Fecha, [Fecha Modificación], Usuario) VALUES
    ('1', 927599, '30001', '0', '20261002', '20261002 10:00', 'vendedora'),
    ('1', 927600, '30001', '0', '20261002', '20261002 10:00', 'vendedora'),
    ('1', 931624, '30002', '0', '20261125', '20261125 10:00', 'vendedora'),
    ('1', 926042, '30003', '0', '20260911', '20260911 13:27', 'vendedora'),
    ('1', 932000, '30004', '0', '20261201', '20261201 10:00', 'vendedora'),
    ('1', 932001, '30005', '0', '20261201', '20261201 10:00', 'vendedora');
SET IDENTITY_INSERT dbo.LinPedidoVta ON;
INSERT INTO dbo.LinPedidoVta (Empresa, [Número], [Nº Orden], Estado) VALUES ('1', 932001, 50, -1);
SET IDENTITY_INSERT dbo.LinPedidoVta OFF;
INSERT INTO dbo.PagosTPV (NumeroOrden, Tipo, Empresa, Cliente, Importe, Estado, FechaCreacion, EmpresaPedido, Pedido) VALUES
    ('AB0000927599', 'TPVVirtual', '1', '30001', 100, 'Autorizado', '20261002', '1', 927599),
    ('AB0000927600', 'TPVVirtual', '1', '30001', 50, 'Autorizado', '20261002', '1', 927600),
    ('AB0000931624', 'TPVVirtual', '1', '30002', 95.59, 'Autorizado', '20261125', '1', 931624),
    ('AB0000926042', 'TPVVirtual', '1', '30003', 70, 'Autorizado', '20260911', '1', 926042),
    ('AB0000932001', 'TPVVirtual', '1', '30005', 20, 'Autorizado', '20261201', '1', 932001);
INSERT INTO dbo.ExtractoCliente (Empresa, [Número], Contacto, Fecha, TipoApunte, [Nº Documento], Importe, ImportePdte, Usuario) VALUES
    ('1', '30001', '0', '20261002', '3', '0000927599', -100, 0, 'NestoAPI'),
    ('1', '30001', '0', '20261002', '3', '0000927600', -50, -50, 'NestoAPI');
INSERT INTO dbo.Prepagos (Empresa, Pedido, Importe, CuentaContable, ConceptoAdicional, Usuario) VALUES
    ('1', 926037, 70, '57200013', 'Enlace pago pedido 926042 AB0000926042', 'NestoAPI'),
    ('1', 932000, 30, '57200013', 'Transferencia', 'Aida');");

            List<(int Total, string Referencia, string Detalle)> filas = Medir("pedido-vacio-con-cobro").Where(f => !f.Referencia.StartsWith("1|93366")).ToList();

            CollectionAssert.AreEquivalent(new[] { "1|927600", "1|931624", "1|932000" }, filas.Select(f => f.Referencia).ToList(),
                "Ni el liquidado (927599), ni el que es un prepago del pedido donde fueron las líneas (926042), ni el que tiene líneas (932001)");
            string conPendiente = filas.Single(f => f.Referencia == "1|927600").Detalle;
            StringAssert.Contains(conPendiente, "cobro contabilizado sin liquidar: 50.00 €");
            Assert.IsFalse(conPendiente.Contains("sin contabilizar,"), conPendiente);
            StringAssert.Contains(filas.Single(f => f.Referencia == "1|931624").Detalle, "cobrado con enlace 95.59 € (1, orden AB0000931624), sin contabilizar");
            string soloPrepago = filas.Single(f => f.Referencia == "1|932000").Detalle;
            StringAssert.Contains(soloPrepago, "prepagos sin facturar 30.00 € (1)");
            Assert.IsFalse(soloPrepago.Contains("enlace"), soloPrepago);
        }

        /// <summary>
        /// Carlos 30/12/26 (pedido 933660): el cobro contabilizado A MANO (apunte del banco en Contabilidad con «TPV {orden}» en el concepto)
        /// tampoco sale. Ni un abono, ni otra empresa, ni otra orden, ni fuera de fechas valen: siguen «sin contabilizar».
        /// </summary>
        [TestMethod]
        public void PedidoVacioConCobro_ContabilizadoAManoConLaOrdenEnElConcepto_NoSale()
        {
            if (motivoSinProbar != null)
            {
                Assert.Inconclusive(motivoSinProbar);
            }
            Ejecutar(baseDatos, @"
INSERT INTO dbo.CabPedidoVta (Empresa, [Número], [Nº Cliente], Contacto, Fecha, [Fecha Modificación], Usuario) VALUES
    ('1', 933660, '41858', '0', '20261202', '20261202 10:00', 'vendedora'),
    ('1', 933661, '41859', '0', '20261202', '20261202 10:00', 'vendedora'),
    ('1', 933662, '41860', '0', '20261202', '20261202 10:00', 'vendedora'),
    ('1', 933663, '41861', '0', '20261202', '20261202 10:00', 'vendedora'),
    ('1', 933664, '41862', '0', '20261202', '20261202 10:00', 'vendedora');
INSERT INTO dbo.PagosTPV (NumeroOrden, Tipo, Empresa, Cliente, Importe, Estado, FechaCreacion, EmpresaPedido, Pedido) VALUES
    ('4C4AF0C41858', 'TPVVirtual', '1', '41858', 48.34, 'Autorizado', '20261202 12:30', '1', 933660),
    ('4C4AF0C41859', 'TPVVirtual', '1', '41859', 48.35, 'Autorizado', '20261202 12:30', '1', 933661),
    ('4C4AF0C41860', 'TPVVirtual', '1', '41860', 48.36, 'Autorizado', '20261202 12:30', '1', 933662),
    ('4C4AF0C41861', 'TPVVirtual', '1', '41861', 48.37, 'Autorizado', '20261202 12:30', '1', 933663),
    ('4C4AF0C41862', 'TPVVirtual', '1', '41862', 48.38, 'Autorizado', '20261202 12:30', '1', 933664);
INSERT INTO dbo.ExtractoCliente (Empresa, [Número], Contacto, Fecha, TipoApunte, [Nº Documento], Importe, ImportePdte, Usuario) VALUES
    ('1', '41858', '0', '20261202', '3', 'NV2620409', -40, 0, 'Administracion'),
    ('1', '41858', '0', '20261202', '3', 'A CUENTA', -8.34, -8.34, 'Administracion');
INSERT INTO dbo.Contabilidad (Empresa, [Nº Cuenta], Concepto, Debe, Haber, Fecha) VALUES
    ('1', '57200013', 'Pago c/41858/0 Efecto NV2620409/1 TPV 4C4AF0C41858', 48.34, 0, '20261202'),
    ('1', '57200013', 'Pago c/41860/0 TPV 4C4AF0C41860', 0, 48.36, '20261202'),
    ('3', '57200013', 'Pago c/41861/0 TPV 4C4AF0C41861', 48.37, 0, '20261202'),
    ('1', '57200013', 'Pago c/41862/0 TPV 4C4AF0C41862', 48.38, 0, '20261115');");

            Dictionary<string, string> filas = Medir("pedido-vacio-con-cobro").Where(f => f.Referencia.StartsWith("1|93366")).ToDictionary(f => f.Referencia, f => f.Detalle);

            CollectionAssert.AreEquivalent(new[] { "1|933661", "1|933662", "1|933663", "1|933664" }, filas.Keys.ToList(),
                "933661 sin apunte, 933662 solo al Haber, 933663 en otra empresa, 933664 de antes del enlace");
            Assert.IsTrue(filas.Values.All(d => d.Contains(", sin contabilizar")));
        }

        /// <summary>
        /// Carlos 30/12/26 (apunte 3076986, pedido 930634): el cobro que se pasó al extracto con «Pasar al extracto» (Nº Documento = el
        /// pedido) no sale mientras el pedido tenga líneas sin facturar; facturado entero, vuelve a salir. Lo demás, como siempre.
        /// </summary>
        [TestMethod]
        public void ExtractoTiendaConPendiente_ElCobroDeUnPedidoSinFacturarNoSale_FacturadoOSinPedidoSi()
        {
            if (motivoSinProbar != null)
            {
                Assert.Inconclusive(motivoSinProbar);
            }
            Ejecutar(baseDatos, @"
INSERT INTO dbo.CabPedidoVta (Empresa, [Número], [Nº Cliente], Contacto, Fecha, [Fecha Modificación], Usuario) VALUES
    ('1', 930634, '31517', '0', '20261118', '20261118 10:00', 'tienda'),
    ('1', 930635, '31517', '0', '20261118', '20261118 10:00', 'tienda'),
    ('1', 930636, '40000', '0', '20261118', '20261118 10:00', 'otro cliente'),
    ('1', 930637, '31517', '0', '20261118', '20261118 10:00', 'tienda');
SET IDENTITY_INSERT dbo.LinPedidoVta ON;
INSERT INTO dbo.LinPedidoVta (Empresa, [Número], [Nº Orden], Estado) VALUES
    ('1', 930634, 6001, 4), ('1', 930634, 6002, 1), ('1', 930635, 6003, 4), ('1', 930636, 6004, 1), ('1', 930637, 6005, -1);
SET IDENTITY_INSERT dbo.LinPedidoVta OFF;
INSERT INTO dbo.ExtractoCliente (Empresa, [Número], Contacto, Fecha, TipoApunte, [Nº Documento], Concepto, Importe, ImportePdte, Usuario, [Fecha Modificación]) VALUES
    ('1', '31517', '0', '20261201', '3', '930634', 'S/Pago pedido 930634 Tienda Online', -11.03, -11.03, 'Administracion', '20261201'),
    ('1', '31517', '0', '20261201', '3', '930635', 'S/Pago pedido 930635 Tienda Online', -12, -12, 'Administracion', '20261201'),
    ('1', '31517', '0', '20261201', '3', '930636', 'Pedido de otro cliente', -13, -13, 'Administracion', '20261201'),
    ('1', '31517', '0', '20261201', '3', 'A CUENTA', 'Cobro sin pedido', -14, -14, 'Administracion', '20261201'),
    ('1', '31517', '0', '20261201', '1', '930637', 'Factura con el número de un pedido', 15, 15, 'Administracion', '20261201');");

            List<string> detalles = Medir("extracto-tienda-con-pendiente").Select(f => f.Detalle).ToList();

            Assert.AreEqual(4, detalles.Count, string.Join(" | ", detalles));
            Assert.IsFalse(detalles.Any(d => d.Contains("930634")), "El pedido 930634 aún tiene una línea en curso");
            foreach (string pendiente in new[] { "-12.00 €", "-13.00 €", "-14.00 €", "15.00 €" })
            {
                Assert.IsTrue(detalles.Any(d => d.Contains(": " + pendiente)), pendiente);
            }
        }
    }
}
