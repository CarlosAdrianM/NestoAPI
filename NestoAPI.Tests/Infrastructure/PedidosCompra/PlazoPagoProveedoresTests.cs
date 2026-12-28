using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.PedidosCompra.PlazoLegalPago;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Tests.Infraestructure;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;
using System.Xml.Linq;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>NestoAPI#923: la regla del plazo de pago a proveedores, el servicio y el controlador. TODOS los datos son inventados.</summary>
    [TestClass]
    public class PlazoPagoProveedoresTests
    {
        private static readonly DateTime DESDE = new DateTime(2027, 1, 1);
        private static readonly DateTime HASTA = new DateTime(2027, 6, 30);
        private static readonly DateTime HOY = new DateTime(2027, 7, 15);
        private static readonly DateTime PAGO = new DateTime(2027, 5, 10);

        /// <summary>Pagada el 10/05/27, a los días indicados de la factura.</summary>
        private static FacturaProveedorPlazo Factura(int dias, decimal importe = 100, string proveedor = "P1", string documento = null) => new FacturaProveedorPlazo
        {
            Proveedor = proveedor,
            Nombre = "PROVEEDOR INVENTADO " + proveedor,
            IvaProveedor = "G21",
            Documento = documento ?? Guid.NewGuid().ToString("N").Substring(0, 10),
            FechaContable = PAGO.AddDays(-dias),
            FechaFactura = PAGO.AddDays(-dias),
            Importe = importe,
            Efectos = 1,
            EfectosPagados = 1,
            UltimoPago = PAGO
        };

        private static FacturaProveedorPlazo Con(FacturaProveedorPlazo f, Action<FacturaProveedorPlazo> cambio)
        {
            cambio(f);
            return f;
        }

        private static PlazoPagoProveedoresDTO Calcular(params FacturaProveedorPlazo[] facturas)
            => ReglaPlazoPagoProveedores.Calcular(facturas, DESDE, HASTA, HOY, detalle: true);

        private static CriterioPlazoPagoDTO Criterio(PlazoPagoProveedoresDTO r, string clave = ReglaPlazoPagoProveedores.FACTURA_TODOS)
            => r.Criterios.Single(c => c.Criterio == clave);

        [TestMethod]
        public void Dia60EnPlazo_Dia61Fuera()
        {
            CriterioPlazoPagoDTO c = Criterio(Calcular(Factura(60, 300), Factura(61, 100)));

            Assert.AreEqual(2, c.Total);
            Assert.AreEqual(1, c.EnPlazo);
            Assert.AreEqual(1, c.FueraDePlazo);
            Assert.AreEqual(50M, c.PorcentajeNumero);
            Assert.AreEqual(75M, c.PorcentajeImporte);
            Assert.AreEqual(60.5M, c.MediaDias);
        }

        [TestMethod]
        public void LaHoraNoCuenta_SoloLosDias()
        {
            FacturaProveedorPlazo f = Con(Factura(60), x => { x.FechaFactura = x.FechaFactura.AddHours(1); x.UltimoPago = PAGO.AddHours(23); });
            Assert.AreEqual(1, Criterio(Calcular(f)).EnPlazo);
        }

        [TestMethod]
        public void Tramos_LosBordesDeCadaUno()
        {
            CriterioPlazoPagoDTO c = Criterio(Calcular(new[] { 60, 61, 65, 66, 75, 76, 90, 91, 120, 121 }.Select(d => Factura(d)).ToArray()));

            CollectionAssert.AreEqual(new[] { "61-65", "66-75", "76-90", "91-120", ">120" }, c.Tramos.Select(t => t.Tramo).ToList());
            CollectionAssert.AreEqual(new[] { 2, 2, 2, 2, 1 }, c.Tramos.Select(t => t.Facturas).ToList());
            Assert.AreEqual(c.FueraDePlazo, c.Tramos.Sum(t => t.Facturas));
            Assert.AreEqual(c.ImporteFueraDePlazo, c.Tramos.Sum(t => t.Importe));
        }

        [TestMethod]
        public void DesdeElAlbaran_CuentaDesdeEl_YSinAlbaranDesdeLaFactura()
        {
            FacturaProveedorPlazo conAlbaran = Con(Factura(63), f => f.FechaAlbaran = f.FechaFactura.AddDays(5));
            PlazoPagoProveedoresDTO r = Calcular(conAlbaran, Factura(61));

            Assert.AreEqual(0, Criterio(r).EnPlazo);
            Assert.AreEqual(0, Criterio(r).SinAlbaran);
            CriterioPlazoPagoDTO albaran = Criterio(r, ReglaPlazoPagoProveedores.ALBARAN_TODOS);
            Assert.AreEqual(2, albaran.Total, "la que no tiene albarán no desaparece");
            Assert.AreEqual(1, albaran.EnPlazo);
            Assert.AreEqual(1, albaran.SinAlbaran);
            Assert.AreEqual(ReglaPlazoPagoProveedores.ALBARAN_TODOS, r.MejorCriterio);
            Assert.AreEqual(1, r.Criterios.Count(c => c.EsElMejor));
            // El detalle va entero con el criterio elegido
            Assert.AreEqual(58, r.Facturas.Single(f => f.FechaAlbaran.HasValue).Dias);
        }

        [TestMethod]
        public void VariosEfectos_CuentaSoloCuandoEstaPagadaEntera()
        {
            // Un efecto pagado y otro sin pagar: todavía no está pagada
            FacturaProveedorPlazo aMedias = Con(Factura(30), f => { f.Efectos = 2; f.EfectosPagados = 1; f.EfectosPendientes = 1; });
            CriterioPlazoPagoDTO c = Criterio(Calcular(aMedias));
            Assert.AreEqual(0, c.Total);
            Assert.AreEqual(1, c.Pendientes);
            Assert.AreEqual(1, c.PendientesFueraDePlazo, "a 30/06 han pasado 81 días");
            Assert.IsNull(c.PorcentajeNumero);
            Assert.IsFalse(c.CumpleObjetivo);

            // Un efecto pagado y el otro compensado con un abono: pagada, por la fecha del pago
            FacturaProveedorPlazo compensada = Con(Factura(30), f => { f.Efectos = 2; f.EfectosPagados = 1; });
            Assert.AreEqual(1, Criterio(Calcular(compensada)).EnPlazo);
        }

        [TestMethod]
        public void Exclusiones_CadaUnaConSuMotivo_YNoCuentanEnElPorcentaje()
        {
            PlazoPagoProveedoresDTO r = Calcular(
                Factura(10),
                Factura(100, -50),
                Con(Factura(100), f => f.GrupoProveedor = "IRP"),
                Con(Factura(100), f => { f.EfectosPagados = 0; f.UltimoPago = null; }),
                Con(Factura(100), f => { f.Efectos = 0; f.EfectosPagados = 0; f.UltimoPago = null; }));
            CriterioPlazoPagoDTO c = Criterio(r);

            Assert.AreEqual(1, c.Total);
            Assert.AreEqual(100M, c.PorcentajeNumero);
            CollectionAssert.AreEquivalent(new[] { ReglaPlazoPagoProveedores.MOTIVO_ABONO, ReglaPlazoPagoProveedores.MOTIVO_NO_COMERCIAL,
                ReglaPlazoPagoProveedores.MOTIVO_SIN_PAGO, ReglaPlazoPagoProveedores.MOTIVO_SIN_EFECTOS }, c.Exclusiones.Select(e => e.Motivo).ToList());
            Assert.IsTrue(c.Exclusiones.All(e => e.Facturas == 1 && !string.IsNullOrEmpty(e.Descripcion)));
            Assert.AreEqual(4, r.Facturas.Count(f => f.Situacion == ReglaPlazoPagoProveedores.EXCLUIDA && f.MotivoExclusion != null && f.EnPlazo == null));
        }

        // Carlos 28/12/26: un proveedor de Canarias (IVA «EX») no es extranjero: la ley de plazos se le aplica igual
        [TestMethod]
        public void Extranjeros_CanariasCeutaYMelillaConNifEspanolCuentanComoEspanoles()
        {
            FacturaProveedorPlazo canario = Con(Factura(90), f => { f.IvaProveedor = "EX"; f.CodPostalProveedor = "35001 "; f.Nif = "B12345678"; });
            FacturaProveedorPlazo melilla = Con(Factura(90), f => { f.IvaProveedor = "EX"; f.CodPostalProveedor = "52001"; f.Nif = "ES12345678Z"; });
            FacturaProveedorPlazo cpQueParece = Con(Factura(90), f => { f.IvaProveedor = "EX"; f.CodPostalProveedor = "35001"; f.Nif = "CHE123456789"; });
            FacturaProveedorPlazo intracomunitario = Con(Factura(90), f => { f.IvaProveedor = "IN"; f.CodPostalProveedor = "38001"; f.Nif = "B12345678"; });
            FacturaProveedorPlazo deFuera = Con(Factura(90), f => { f.IvaProveedor = "EX"; f.CodPostalProveedor = "10115"; f.Nif = "B12345678"; });

            Assert.IsFalse(ReglaPlazoPagoProveedores.EsExtranjero(canario));
            Assert.IsFalse(ReglaPlazoPagoProveedores.EsExtranjero(melilla));
            Assert.IsTrue(ReglaPlazoPagoProveedores.EsExtranjero(cpQueParece), "Sin NIF de forma española, extranjero como antes");
            Assert.IsTrue(ReglaPlazoPagoProveedores.EsExtranjero(intracomunitario), "«IN» es de otro país de la Unión, diga lo que diga el código postal");
            Assert.IsTrue(ReglaPlazoPagoProveedores.EsExtranjero(deFuera));
            Assert.IsFalse(ReglaPlazoPagoProveedores.EsExtranjero(Factura(10)));
        }

        [TestMethod]
        public void Extranjeros_SoloSeQuitanSiMejoran_YAIgualdadSeQuedan()
        {
            FacturaProveedorPlazo intracomunitaria = Con(Factura(90), f => f.IvaProveedor = "IN ");
            FacturaProveedorPlazo deFuera = Con(Factura(90), f => f.IvaProveedor = "EX");
            PlazoPagoProveedoresDTO empeoran = Calcular(Factura(10), intracomunitaria, deFuera);
            Assert.AreEqual(ReglaPlazoPagoProveedores.FACTURA_SIN_EXTRANJEROS, empeoran.MejorCriterio);
            CriterioPlazoPagoDTO sin = Criterio(empeoran, ReglaPlazoPagoProveedores.FACTURA_SIN_EXTRANJEROS);
            Assert.AreEqual(1, sin.Total);
            Assert.AreEqual(2, sin.Exclusiones.Single(e => e.Motivo == ReglaPlazoPagoProveedores.MOTIVO_EXTRANJERO).Facturas);
            Assert.AreEqual(3, Criterio(empeoran).Total);

            FacturaProveedorPlazo buena = Con(Factura(10), f => f.IvaProveedor = "IN");
            Assert.AreEqual(ReglaPlazoPagoProveedores.FACTURA_TODOS, Calcular(Factura(10), buena).MejorCriterio);
        }

        [TestMethod]
        public void Periodo_CuentaElDiaDelPago_NoElDeLaFactura()
        {
            FacturaProveedorPlazo delAnnoAnterior = Con(Factura(90), f => { f.UltimoPago = DESDE; f.FechaFactura = f.FechaContable = DESDE.AddDays(-90); });
            FacturaProveedorPlazo pagadaAntes = Con(Factura(90), f => { f.UltimoPago = DESDE.AddDays(-1); f.FechaFactura = f.FechaContable = DESDE.AddDays(-91); });
            FacturaProveedorPlazo ultimoDia = Con(Factura(10), f => { f.UltimoPago = HASTA; f.FechaFactura = f.FechaContable = HASTA.AddDays(-10); });
            // Pagada ya, pero después del periodo: a la fecha de corte se debía
            FacturaProveedorPlazo despues = Con(Factura(70), f => { f.UltimoPago = HASTA.AddDays(1); f.FechaFactura = f.FechaContable = HASTA.AddDays(-61); });
            CriterioPlazoPagoDTO c = Criterio(Calcular(delAnnoAnterior, pagadaAntes, ultimoDia, despues));

            Assert.AreEqual(2, c.Total);
            Assert.AreEqual(1, c.EnPlazo);
            Assert.AreEqual(1, c.PendientesFueraDePlazo);
        }

        [TestMethod]
        public void Pendientes_EnElDia60TodaviaNoHanSuperadoElPlazo()
        {
            FacturaProveedorPlazo Pendiente(int dias) => Con(Factura(0, 40), f =>
            {
                f.FechaFactura = f.FechaContable = HASTA.AddDays(-dias);
                f.EfectosPagados = 0; f.EfectosPendientes = 1; f.UltimoPago = null;
            });
            CriterioPlazoPagoDTO c = Criterio(Calcular(Pendiente(60), Pendiente(61), Pendiente(700)));

            Assert.AreEqual(3, c.Pendientes);
            Assert.AreEqual(2, c.PendientesFueraDePlazo);
            Assert.AreEqual(80M, c.ImportePendientesFueraDePlazo);
        }

        [TestMethod]
        public void PeriodoSinTerminar_LasPendientesSeMiranAHoy()
        {
            PlazoPagoProveedoresDTO r = ReglaPlazoPagoProveedores.Calcular(new List<FacturaProveedorPlazo>(), DESDE, new DateTime(2027, 12, 31), HOY);
            Assert.AreEqual(HOY, r.FechaCorte);
            Assert.IsNull(r.Facturas);
            Assert.IsNull(r.Proveedores);
        }

        [TestMethod]
        public void Objetivo_NoSeCumplePorElRedondeo()
        {
            // 9 de 10 = 90 %: cumple
            CriterioPlazoPagoDTO justo = Criterio(Calcular(Enumerable.Range(0, 10).Select(n => Factura(n == 0 ? 61 : 60)).ToArray()));
            Assert.IsTrue(justo.CumpleObjetivo);
            Assert.AreEqual(0, justo.FaltanParaObjetivo);

            // 17.999 de 20.000 = 89,995 %, que se lee «90,00»: no cumple
            CriterioPlazoPagoDTO casi = Criterio(ReglaPlazoPagoProveedores.Calcular(
                Enumerable.Range(0, 20000).Select(n => Factura(n < 2001 ? 61 : 60)), DESDE, HASTA, HOY));
            Assert.AreEqual(90M, casi.PorcentajeNumero);
            Assert.IsFalse(casi.CumpleObjetivo);
            Assert.AreEqual(1, casi.FaltanParaObjetivo);
        }

        [TestMethod]
        public void PorProveedor_TardiasMediaYCoste_DeMasAMenos()
        {
            List<ProveedorPlazoPagoDTO> p = Calcular(Factura(60, 100, "BUENO"), Factura(62, 100, "MALO"), Factura(70, 10, "MALO"), Factura(30, 10, "MALO")).Proveedores;

            CollectionAssert.AreEqual(new[] { "MALO", "BUENO" }, p.Select(x => x.Proveedor).ToList());
            Assert.AreEqual(3, p[0].Facturas);
            Assert.AreEqual(2, p[0].FueraDePlazo);
            Assert.AreEqual(54M, p[0].MediaDias);
            Assert.AreEqual(66M, p[0].MediaDiasFueraDePlazo);
            Assert.AreEqual(300M, p[0].EurosPorDiaDeMas);
            Assert.IsNull(p[1].MediaDiasFueraDePlazo);
        }

        [TestMethod]
        public void DocumentoRepetido_Avisa()
        {
            Assert.AreEqual(1, Calcular(Factura(10, documento: "D1"), Factura(20, documento: "D1")).Avisos.Count);
            Assert.AreEqual(0, Calcular(Factura(10, documento: "D1"), Factura(20, documento: "D1", proveedor: "P2")).Avisos.Count);
        }

        // ----- Servicio y controlador -----

        private static ProveedoresPlazoPagoController Controlador(ILectorPlazoPagoProveedores lector, params string[] roles)
            => new ProveedoresPlazoPagoController(() => new ServicioPlazoPagoProveedores(lector, () => HOY))
            {
                User = new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Prueba", "Bearer"), roles),
                Request = new HttpRequestMessage()
            };

        [TestMethod]
        public async Task Get_SoloDireccionInformaticaYAdministracion()
        {
            var lector = A.Fake<ILectorPlazoPagoProveedores>();
            foreach (string grupo in new[] { "Compras", "Almacén", "Tiendas" })
            {
                var no = await Controlador(lector, grupo).GetPlazoPago() as NegotiatedContentResult<string>;
                Assert.AreEqual(HttpStatusCode.Forbidden, no?.StatusCode, grupo);
            }
            A.CallTo(lector).MustNotHaveHappened();
            foreach (string grupo in new[] { "Dirección", "Informática", "Administración" })
            {
                Assert.IsInstanceOfType(await Controlador(lector, grupo).GetPlazoPago(), typeof(OkNegotiatedContentResult<PlazoPagoProveedoresDTO>), grupo);
            }
            Assert.IsTrue(typeof(ProveedoresPlazoPagoController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            Assert.IsTrue(typeof(ProveedoresPlazoPagoController).GetCustomAttributes(typeof(CerradoAClientesTiendaAttribute), true).Any());
        }

        [TestMethod]
        public async Task Get_SinFechas_LoQueVaDelAnno_EmpresaUno_YLeeFacturasDeAntes()
        {
            var lector = A.Fake<ILectorPlazoPagoProveedores>();
            var r = await Controlador(lector, "Dirección").GetPlazoPago() as OkNegotiatedContentResult<PlazoPagoProveedoresDTO>;

            Assert.AreEqual("1", r.Content.Empresa);
            Assert.AreEqual(DESDE, r.Content.Desde);
            Assert.AreEqual(HOY, r.Content.Hasta);
            A.CallTo(() => lector.Leer("1", new DateTime(2024, 1, 1), HOY)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(1, r.Content.Avisos.Count, "dice desde qué fecha se han leído");
        }

        [TestMethod]
        public async Task Get_PeriodoOCriterioIncorrecto_400SinLeer()
        {
            var lector = A.Fake<ILectorPlazoPagoProveedores>();
            ProveedoresPlazoPagoController c = Controlador(lector, "Informática");

            Assert.AreEqual(ServicioPlazoPagoProveedores.MENSAJE_FECHAS, ((BadRequestErrorMessageResult)await c.GetPlazoPago(desde: HASTA, hasta: DESDE)).Message);
            Assert.AreEqual(ServicioPlazoPagoProveedores.MENSAJE_PERIODO, ((BadRequestErrorMessageResult)await c.GetPlazoPago(desde: HOY.AddYears(-4))).Message);
            Assert.AreEqual(ServicioPlazoPagoProveedores.MENSAJE_FUTURO,
                ((BadRequestErrorMessageResult)await c.GetPlazoPago(desde: HOY.AddDays(1), hasta: HOY.AddDays(2))).Message);
            Assert.AreEqual(ServicioPlazoPagoProveedores.MENSAJE_CRITERIO, ((BadRequestErrorMessageResult)await c.GetPlazoPago(criterio: "ElQueSea")).Message);
            A.CallTo(lector).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Get_ConCriterio_ElDetalleVaConEse()
        {
            var lector = A.Fake<ILectorPlazoPagoProveedores>();
            A.CallTo(() => lector.Leer(A<string>._, A<DateTime>._, A<DateTime>._)).Returns(new List<FacturaProveedorPlazo> { Factura(10) });
            var r = await Controlador(lector, "Administración").GetPlazoPago(detalle: true, criterio: "albarantodos") as OkNegotiatedContentResult<PlazoPagoProveedoresDTO>;

            Assert.AreEqual(ReglaPlazoPagoProveedores.ALBARAN_TODOS, r.Content.CriterioDelDetalle);
            Assert.AreEqual(ReglaPlazoPagoProveedores.FACTURA_TODOS, r.Content.MejorCriterio);
            Assert.AreEqual(1, r.Content.Facturas.Count);
        }
    }

    /// <summary>
    /// LA consulta contra un SQL Server de verdad (LocalDB; sin ella, Inconclusive), con las tablas desde el SSDL. LiquidacionesProveedores no
    /// está en el EDMX: se crea con las columnas que usan el script de control de Carlos y la gemela de clientes.
    /// </summary>
    [TestClass]
    public class PlazoPagoProveedoresLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";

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

        [TestMethod]
        public async Task Consulta_FacturasConSusEfectosPagosYAlbaran()
        {
            string baseDatos = "NestoApiTest_PlazoPago_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
            }
            catch (Exception ex)
            {
                Assert.Inconclusive("Sin LocalDB no se puede probar la consulta contra SQL de verdad: " + ex.Message);
            }
            try
            {
                XDocument ssdl = EsquemaDesdeSsdl.Leer();
                foreach (string tabla in new[] { "ExtractoProveedor", "Proveedores", "LinPedidoCmp" })
                {
                    Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
                }
                Ejecutar(baseDatos, @"
CREATE TABLE dbo.LiquidacionesProveedores (Empresa char(3) NOT NULL, [Nº Orden] int NOT NULL, [Nº Orden Liq] int NOT NULL);
INSERT dbo.Proveedores (Empresa, [Número], Contacto, Nombre, IVA, Grupo, Usuario) VALUES
 ('1', '10', '0', 'INVENTADO DIEZ', 'IN', 'PRO', 'x'), ('1', '10', '1', 'OTRO CONTACTO', 'G21', 'PRO', 'x'), ('3', '10', '0', 'OTRA EMPRESA', 'G21', 'PRO', 'x');
SET IDENTITY_INSERT dbo.ExtractoProveedor ON;
INSERT dbo.ExtractoProveedor (Empresa, [NºOrden], [Número], Contacto, Fecha, FechaProveedor, TipoApunte, [NºDocumento], [NºDocumentoProv], Importe, ImportePdte, Usuario) VALUES
 ('1', 1, '10', '0', '2027-01-10', '2027-01-05', '1', 'F1', 'A-1', 200, 0, 'x'),
 ('1', 2, '10', '0', '2027-01-10', NULL, '2', 'F1', NULL, 100, 0, 'x'),
 ('1', 3, '10', '0', '2027-01-10', NULL, '2', 'F1', NULL, 100, 0.01, 'x'),
 ('1', 4, '10', '0', '2027-02-10', NULL, '3', 'PAGO', NULL, -100, 0, 'x'),
 ('1', 5, '10', '0', '2027-03-10', NULL, '3', 'PAGO', NULL, -100, 0, 'x'),
 ('1', 6, '10', '0', '2027-01-11', NULL, '1', 'F2', NULL, 50, 0, 'x'),
 ('1', 7, '10', '0', '2027-01-11', NULL, '2', 'F2', NULL, 50, 50, 'x'),
 ('1', 8, '10', '0', '2027-01-12', NULL, '1', 'F3', NULL, 60, 0, 'x'),
 ('1', 9, '10', '0', '2027-01-12', NULL, '2', 'F3', NULL, 60, 0, 'x'),
 ('1', 10, '10', '0', '2027-01-13', NULL, '1', 'AB', NULL, -60, 0, 'x'),
 ('1', 11, '10', '0', '2027-01-13', NULL, '2', 'AB', NULL, -60, 0, 'x'),
 ('1', 12, '99', '0', '2027-01-31 18:00', NULL, '1', 'F4', NULL, 70, 0, 'x'),
 ('1', 13, '10', '0', '2027-02-01', NULL, '1', 'F5', NULL, 70, 0, 'x'),
 ('3', 14, '10', '0', '2027-01-10', NULL, '1', 'F1', NULL, 70, 0, 'x');
SET IDENTITY_INSERT dbo.ExtractoProveedor OFF;
INSERT dbo.LiquidacionesProveedores (Empresa, [Nº Orden], [Nº Orden Liq]) VALUES
 ('1', 2, 4), ('1', 4, 2), ('1', 3, 5), ('1', 5, 3), ('1', 9, 11), ('1', 11, 9);
INSERT dbo.LinPedidoCmp (Empresa, [Número], [NºProveedor], [NºFactura], [FechaAlbarán], Usuario) VALUES
 ('1', 500, '10', 'F1', '2027-01-02', 'x'), ('1', 500, '10', 'F1', '2027-01-08', 'x'), ('1', 501, '10', NULL, '2027-01-20', 'x'), ('3', 500, '10', 'F1', '2027-01-25', 'x');");

                List<FacturaProveedorPlazo> facturas = await new LectorPlazoPagoProveedoresSql(SERVIDOR + ";Initial Catalog=" + baseDatos)
                    .Leer("1", new DateTime(2027, 1, 1), new DateTime(2027, 1, 31));

                CollectionAssert.AreEquivalent(new[] { "F1", "F2", "F3", "AB", "F4" }, facturas.Select(f => f.Documento).ToList(), "ni otra empresa ni fuera de fechas");
                FacturaProveedorPlazo dosPagos = facturas.Single(f => f.Documento == "F1");
                Assert.AreEqual("INVENTADO DIEZ", dosPagos.Nombre);
                Assert.AreEqual("IN", dosPagos.IvaProveedor);
                Assert.AreEqual("A-1", dosPagos.DocumentoProveedor);
                Assert.AreEqual(new DateTime(2027, 1, 5), dosPagos.FechaFactura, "la del proveedor antes que la contable");
                Assert.AreEqual(new DateTime(2027, 1, 8), dosPagos.FechaAlbaran, "el último albarán");
                Assert.AreEqual(new DateTime(2027, 3, 10), dosPagos.UltimoPago, "el último pago");
                Assert.AreEqual(2, dosPagos.Efectos);
                Assert.AreEqual(2, dosPagos.EfectosPagados);
                Assert.AreEqual(0, dosPagos.EfectosPendientes, "un céntimo no es deuda");
                Assert.AreEqual(200M, dosPagos.Importe);

                Assert.AreEqual(1, facturas.Single(f => f.Documento == "F2").EfectosPendientes);
                FacturaProveedorPlazo compensada = facturas.Single(f => f.Documento == "F3");
                Assert.AreEqual(0, compensada.EfectosPagados, "liquidada con un abono, no con un pago");
                Assert.IsNull(compensada.UltimoPago);
                Assert.AreEqual(0, compensada.EfectosPendientes);
                Assert.AreEqual(0, facturas.Single(f => f.Documento == "F4").Efectos);
                Assert.IsNull(facturas.Single(f => f.Documento == "F4").Nombre, "sin ficha de proveedor también sale");
            }
            finally
            {
                SqlConnection.ClearAllPools();
                Ejecutar("master", $"ALTER DATABASE [{baseDatos}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{baseDatos}]");
            }
        }
    }
}
