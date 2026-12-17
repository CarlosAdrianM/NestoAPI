using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Models;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>
    /// Tests de ExtractosClienteController.
    /// Issue NestoAPI#168 (TiendasNuevaVision#29): parámetro opcional filtrarPorEmpresa.
    /// </summary>
    [TestClass]
    public class ExtractosClienteControllerTests
    {
        private NVEntities db;
        private DbSet<ExtractoCliente> fakeExtractos;
        private DbSet<CabFacturaVta> fakeFacturas;
        private ExtractosClienteController controller;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            fakeExtractos = A.Fake<DbSet<ExtractoCliente>>(o => o.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => db.ExtractosCliente).Returns(fakeExtractos);
            // NestoAPI#492: la proyección consulta CabFacturaVtas para el flag tieneFactura.
            fakeFacturas = A.Fake<DbSet<CabFacturaVta>>(o => o.Implements<IQueryable<CabFacturaVta>>().Implements<IDbAsyncEnumerable<CabFacturaVta>>());
            ConfigurarFakeDbSet(fakeFacturas, new List<CabFacturaVta>().AsQueryable());
            A.CallTo(() => db.CabsFacturasVtas).Returns(fakeFacturas);

            controller = new ExtractosClienteController(A.Fake<IServicioCorreoElectronico>(), db);
        }

        // NestoAPI#492: el nº de documento de un movimiento puede ser una factura existente.

        [TestMethod]
        public void GetExtractosCliente_TieneFactura_SoloCuandoElDocumentoEsUnaFacturaDeLaMismaEmpresa()
        {
            ExtractoCliente factura = Crear("1", "CLI1", "1", new DateTime(2026, 1, 15));
            factura.Nº_Documento = "NV26/001234";
            ExtractoCliente recibo = Crear("1", "CLI1", "1", new DateTime(2026, 2, 10));
            recibo.Nº_Documento = "REMESA 17";
            ExtractoCliente otraEmpresa = Crear("3", "CLI1", "1", new DateTime(2026, 3, 5));
            otraEmpresa.Nº_Documento = "NV26/001234";
            ConfigurarFakeDbSet(fakeExtractos, new List<ExtractoCliente> { factura, recibo, otraEmpresa }.AsQueryable());
            ConfigurarFakeDbSet(fakeFacturas, new List<CabFacturaVta>
            {
                new CabFacturaVta { Empresa = "1", Número = "NV26/001234", Nº_Cliente = "CLI1" }
            }.AsQueryable());

            List<ExtractoClienteDTO> resultado = controller.GetExtractosCliente("1", "CLI1", "1", new DateTime(2026, 1, 1), new DateTime(2026, 12, 31)).ToList();

            Assert.IsTrue(resultado.Single(r => r.fecha == new DateTime(2026, 1, 15)).tieneFactura, "Documento que es factura de la empresa 1");
            Assert.IsFalse(resultado.Single(r => r.fecha == new DateTime(2026, 2, 10)).tieneFactura, "Un recibo no es factura");
            Assert.IsFalse(resultado.Single(r => r.fecha == new DateTime(2026, 3, 5)).tieneFactura, "Mismo número pero de otra empresa");
        }

        [TestMethod]
        public void GetExtractosCliente_SinFiltrarPorEmpresa_DevuelveMovimientosDeTodasLasEmpresas()
        {
            // Arrange: misma Número de cliente en empresas 1 y 2.
            var datos = new List<ExtractoCliente>
            {
                Crear("1", "CLI1", "1", new DateTime(2026, 1, 15)),
                Crear("2", "CLI1", "1", new DateTime(2026, 2, 10)),
                Crear("3", "CLI1", "1", new DateTime(2026, 3, 5))
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeExtractos, datos);

            // Act (default filtrarPorEmpresa = false)
            var resultado = controller.GetExtractosCliente(
                empresa: "1",
                cliente: "CLI1",
                tipoApunte: "1",
                fechaDesde: new DateTime(2026, 1, 1),
                fechaHasta: new DateTime(2026, 12, 31))
                .ToList();

            // Assert: salen los 3 (retrocompatibilidad con Nesto/NestoApp)
            Assert.AreEqual(3, resultado.Count);
        }

        [TestMethod]
        public void GetExtractosCliente_ConFiltrarPorEmpresa_DevuelveSoloLaEmpresaPedida()
        {
            // Arrange: dos movimientos en empresa "1" y uno en empresa "2".
            var datos = new List<ExtractoCliente>
            {
                Crear("1", "CLI1", "1", new DateTime(2026, 1, 15)),
                Crear("1", "CLI1", "1", new DateTime(2026, 2, 10)),
                Crear("2", "CLI1", "1", new DateTime(2026, 3, 5))
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeExtractos, datos);

            // Act
            var resultado = controller.GetExtractosCliente(
                empresa: "1",
                cliente: "CLI1",
                tipoApunte: "1",
                fechaDesde: new DateTime(2026, 1, 1),
                fechaHasta: new DateTime(2026, 12, 31),
                filtrarPorEmpresa: true)
                .ToList();

            // Assert: solo las dos de empresa "1"
            Assert.AreEqual(2, resultado.Count);
            Assert.IsTrue(resultado.All(e => e.empresa == "1"));
        }

        [TestMethod]
        public void GetExtractosCliente_ConFiltrarPorEmpresa_YSinMovimientosDeEsaEmpresa_DevuelveVacio()
        {
            // Arrange: cliente con compras únicamente en empresas 2 y 3. Al pedir
            // filtrarPorEmpresa=true empresa="1" no debería devolver nada.
            var datos = new List<ExtractoCliente>
            {
                Crear("2", "CLI1", "1", new DateTime(2026, 1, 15)),
                Crear("3", "CLI1", "1", new DateTime(2026, 2, 10))
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeExtractos, datos);

            // Act
            var resultado = controller.GetExtractosCliente(
                empresa: "1",
                cliente: "CLI1",
                tipoApunte: "1",
                fechaDesde: new DateTime(2026, 1, 1),
                fechaHasta: new DateTime(2026, 12, 31),
                filtrarPorEmpresa: true)
                .ToList();

            Assert.AreEqual(0, resultado.Count);
        }

        // ----- Carlos 27/11/26 (NestoAPI#876): incluirEquivalentes, solo en lectura y solo si se pide -----

        private IClientesEquivalentes EquivalentesDe26815()
        {
            IClientesEquivalentes equivalentes = A.Fake<IClientesEquivalentes>();
            A.CallTo(() => equivalentes.Todas(A<string>._, "26815")).Returns(Task.FromResult<IReadOnlyList<string>>(new List<string> { "26815", "8244" }));
            controller.ClientesEquivalentes = equivalentes;
            return equivalentes;
        }

        [TestMethod]
        public void GetExtractosCliente_Movimientos_SinIncluirEquivalentes_SoloLaFichaYNiSeMiran()
        {
            IClientesEquivalentes equivalentes = EquivalentesDe26815();
            ConfigurarFakeDbSet(fakeExtractos, new List<ExtractoCliente>
            {
                Crear("1", "26815", "1", new DateTime(2026, 11, 20)),
                Crear("1", "8244", "1", new DateTime(2026, 3, 1))
            }.AsQueryable());

            List<ExtractoClienteDTO> r = controller.GetExtractosCliente("1", "26815", "1", new DateTime(2026, 1, 1), new DateTime(2026, 12, 31)).ToList();

            CollectionAssert.AreEqual(new[] { "26815" }, r.Select(e => e.cliente).ToList());
            A.CallTo(() => equivalentes.Todas(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void GetExtractosCliente_Movimientos_ConEquivalentes_LosDeLasDosFichasYCadaUnoConLaSuya()
        {
            EquivalentesDe26815();
            ConfigurarFakeDbSet(fakeExtractos, new List<ExtractoCliente>
            {
                Crear("1", "26815", "1", new DateTime(2026, 11, 20)),
                Crear("1", "8244", "1", new DateTime(2026, 3, 1)),
                Crear("1", "11111", "1", new DateTime(2026, 5, 1))
            }.AsQueryable());

            List<ExtractoClienteDTO> r = controller.GetExtractosCliente("1", "26815", "1", new DateTime(2026, 1, 1), new DateTime(2026, 12, 31),
                incluirEquivalentes: true).ToList();

            CollectionAssert.AreEqual(new[] { "8244", "26815" }, r.Select(e => e.cliente).ToList(), "Por fecha, cada uno con su ficha");
        }

        [TestMethod]
        public void GetExtractosCliente_Pendiente_ConEquivalentes_TambienLoDeLaOtraFicha()
        {
            EquivalentesDe26815();
            ExtractoCliente propio = Crear("1", "26815", "1", new DateTime(2026, 11, 20));
            propio.ImportePdte = 10m;
            ExtractoCliente deLaOtra = Crear("1", "8244", "1", new DateTime(2026, 3, 1));
            deLaOtra.ImportePdte = 25m;
            ConfigurarFakeDbSet(fakeExtractos, new List<ExtractoCliente> { propio, deLaOtra }.AsQueryable());

            Assert.AreEqual(1, controller.GetExtractosCliente("26815").Count(), "Por defecto, como siempre");
            CollectionAssert.AreEquivalent(new[] { "26815", "8244" }, controller.GetExtractosCliente("26815", incluirEquivalentes: true).Select(e => e.cliente).ToList());
        }

        // ----- Pago de un efecto liquidado, A5 (Carlos 11/12/26): reservadoA -----

        [TestMethod]
        public void GetExtractosCliente_Pendiente_CobroReservadoVivo_LlevaReservadoA_YLosDemasNo()
        {
            ExtractoCliente cobro = Crear("1", "39346", "3", new DateTime(2026, 12, 3));
            cobro.Nº_Orden = 900;
            cobro.Nº_Documento = "NV2619417";
            cobro.ImportePdte = -124m;
            ExtractoCliente aCuenta = Crear("1", "39346", "3", new DateTime(2026, 12, 4));
            aCuenta.Nº_Orden = 901;
            aCuenta.Nº_Documento = "A CUENTA";
            aCuenta.ImportePdte = -50m;
            ConfigurarFakeDbSet(fakeExtractos, new List<ExtractoCliente> { cobro, aCuenta }.AsQueryable());
            List<string> leidos = null;
            controller.LeerCobrosReservados = clientes =>
            {
                leidos = clientes.ToList();
                return new List<NestoAPI.Models.Picking.CobroReservadoSaldo>
                {
                    new NestoAPI.Models.Picking.CobroReservadoSaldo { Empresa = "1", Cliente = "39346", NumOrdenCobro = 900, Documento = "NV2619417", Referencia = "NV2619417/1" }
                };
            };

            List<ExtractoClienteDTO> resultado = controller.GetExtractosCliente("39346").ToList();

            CollectionAssert.AreEqual(new[] { "39346" }, leidos, "Una lectura para los clientes del extracto");
            Assert.AreEqual("NV2619417/1", resultado.Single(e => e.id == 900).reservadoA);
            Assert.IsNull(resultado.Single(e => e.id == 901).reservadoA);
        }

        [TestMethod]
        public void GetExtractosCliente_Pendiente_SinSaldosAFavor_NiSeMiranLasReservas()
        {
            ExtractoCliente factura = Crear("1", "39346", "1", new DateTime(2026, 12, 3));
            factura.ImportePdte = 10m;
            ConfigurarFakeDbSet(fakeExtractos, new List<ExtractoCliente> { factura }.AsQueryable());
            bool leido = false;
            controller.LeerCobrosReservados = c => { leido = true; return new List<NestoAPI.Models.Picking.CobroReservadoSaldo>(); };
            Assert.AreEqual(1, controller.GetExtractosCliente("39346").Count());
            Assert.IsFalse(leido);
        }

        // ----- Carlos 11/12/26: la cartera pendiente, solo de las empresas 1 y 3 (EmpresasDeLaDeuda) -----

        [TestMethod]
        public void GetExtractosCliente_Pendiente_SoloDeLasEmpresas1Y3_LoDeLa4NoSale()
        {
            ExtractoCliente de1 = Crear("1", "31517", "2", new DateTime(2026, 11, 3));
            de1.Nº_Orden = 1;
            de1.ImportePdte = 10m;
            ExtractoCliente de3 = Crear("3", "31517", "2", new DateTime(2026, 11, 4));
            de3.Nº_Orden = 3;
            de3.ImportePdte = 20m;
            ExtractoCliente de4 = Crear("4", "31517", "2", new DateTime(2019, 5, 6));
            de4.Nº_Orden = 4;
            de4.ImportePdte = 14.40m;
            ConfigurarFakeDbSet(fakeExtractos, new List<ExtractoCliente> { de1, de3, de4 }.AsQueryable());

            List<ExtractoClienteDTO> resultado = controller.GetExtractosCliente("31517").ToList();

            CollectionAssert.AreEquivalent(new[] { 1, 3 }, resultado.Select(e => e.id).ToList(), "La 3 sale como la 1; la 4, no");
        }

        // ----- DeudaVencida (Nesto#340, 1C.8 slice 2) -----

        [TestMethod]
        public void GetDeudaVencida_SumaSoloLoVencidoDeLasEmpresas1Y3()
        {
            var vencidoHace30 = ConDeuda(Crear("1", "9471", "1", DateTime.Today), -30, 100.50m);
            var vencidoEspejo = ConDeuda(Crear("3", "9471", "1", DateTime.Today), -10, 49.50m);
            var noVencido = ConDeuda(Crear("1", "9471", "1", DateTime.Today), 30, 500m);
            var otraEmpresa = ConDeuda(Crear("5", "9471", "1", DateTime.Today), -30, 999m);
            var pagado = ConDeuda(Crear("1", "9471", "1", DateTime.Today), -30, 0m);
            var otroCliente = ConDeuda(Crear("1", "11111", "1", DateTime.Today), -30, 999m);
            ConfigurarFakeDbSet(fakeExtractos, new List<ExtractoCliente>
            {
                vencidoHace30, vencidoEspejo, noVencido, otraEmpresa, pagado, otroCliente
            }.AsQueryable());

            var resultado = controller.GetDeudaVencida("9471", "0")
                as System.Web.Http.Results.OkNegotiatedContentResult<decimal>;

            Assert.IsNotNull(resultado);
            Assert.AreEqual(150m, resultado.Content, "100,50 (emp. 1) + 49,50 (espejo): sin lo no vencido, pagado, de otras empresas u otros clientes");
        }

        [TestMethod]
        public void GetDeudaVencida_SinMovimientos_DevuelveCero()
        {
            ConfigurarFakeDbSet(fakeExtractos, new List<ExtractoCliente>().AsQueryable());

            var resultado = controller.GetDeudaVencida("9471", "0")
                as System.Web.Http.Results.OkNegotiatedContentResult<decimal>;

            Assert.IsNotNull(resultado);
            Assert.AreEqual(0m, resultado.Content);
        }

        // ----- SaldoAFavor (Nesto#505: avisar de lo que el cliente tiene a su favor antes de cobrarle) -----

        private static ExtractoCliente APendiente(ExtractoCliente extracto, decimal importePendiente, string concepto = "", string estado = "")
        {
            extracto.ImportePdte = importePendiente;
            extracto.Concepto = concepto;
            extracto.Estado = estado;
            return extracto;
        }

        [TestMethod]
        public void GetSaldoAFavor_SumaEnPositivoLoPendienteNegativoDeLasEmpresas1Y3()
        {
            var entregaACuenta = APendiente(Crear("1", "15191", "3", new DateTime(2026, 9, 12)), -30m, "Entrega a cuenta ");
            var abono = APendiente(Crear("3", "15191", "1", new DateTime(2026, 8, 1)), -12.50m, "Abono");
            abono.Contacto = "2  ";
            var deuda = APendiente(Crear("1", "15191", "1", new DateTime(2026, 9, 20)), 80m);
            var saldado = APendiente(Crear("1", "15191", "3", new DateTime(2026, 7, 1)), 0m);
            var otraEmpresa = APendiente(Crear("5", "15191", "3", new DateTime(2026, 9, 1)), -999m);
            var otroCliente = APendiente(Crear("1", "11111", "3", new DateTime(2026, 9, 1)), -999m);
            var retenido = APendiente(Crear("1", "15191", "3", new DateTime(2026, 9, 1)), -999m, estado: "RTN");
            ConfigurarFakeDbSet(fakeExtractos, new List<ExtractoCliente>
            {
                entregaACuenta, abono, deuda, saldado, otraEmpresa, otroCliente, retenido
            }.AsQueryable());

            var resultado = controller.GetSaldoAFavor("15191")
                as System.Web.Http.Results.OkNegotiatedContentResult<SaldoAFavorClienteDTO>;

            Assert.IsNotNull(resultado);
            Assert.AreEqual(42.50m, resultado.Content.Total, "30 + 12,50: la deuda no resta (eso es otra cosa) y lo retenido no cuenta");
            Assert.AreEqual(80m, resultado.Content.PendienteDePago, "Lo que debe va aparte, para que se vea si lo «a favor» es un cobro sin casar");
            Assert.AreEqual(2, resultado.Content.Movimientos.Count);
            MovimientoAFavorDTO primero = resultado.Content.Movimientos[0];
            Assert.AreEqual(new DateTime(2026, 8, 1), primero.Fecha, "Del más antiguo al más reciente");
            Assert.AreEqual(12.50m, primero.Importe);
            Assert.AreEqual("2", primero.Contacto);
            Assert.AreEqual("3", primero.Empresa);
            Assert.AreEqual("Entrega a cuenta", resultado.Content.Movimientos[1].Concepto);
        }

        [TestMethod]
        public void GetSaldoAFavor_SinNadaAFavor_CeroYListaVacia()
        {
            ConfigurarFakeDbSet(fakeExtractos, new List<ExtractoCliente>
            {
                APendiente(Crear("1", "15191", "1", new DateTime(2026, 9, 20)), 80m)
            }.AsQueryable());

            var resultado = controller.GetSaldoAFavor("15191")
                as System.Web.Http.Results.OkNegotiatedContentResult<SaldoAFavorClienteDTO>;

            Assert.AreEqual(0m, resultado.Content.Total);
            Assert.AreEqual(0, resultado.Content.Movimientos.Count);
        }

        [TestMethod]
        public void GetSaldoAFavor_SinCliente_BadRequest()
        {
            Assert.IsInstanceOfType(controller.GetSaldoAFavor(" "), typeof(System.Web.Http.Results.BadRequestErrorMessageResult));
        }

        // ----- PutExtractoCliente (#297: CK_ExtractoCliente = un impagado no puede tener CCC) -----

        [TestMethod]
        public async System.Threading.Tasks.Task Put_PonerCccAUnImpagado_Devuelve400SinGuardar()
        {
            var impagado = Crear("1", "9471", Constantes.ExtractosCliente.TiposApunte.IMPAGADO, DateTime.Today);
            impagado.Nº_Orden = 77;
            impagado.FechaVto = DateTime.Today;
            impagado.Estado = "";
            impagado.FormaPago = "RCB";
            ConfigurarFakeDbSet(fakeExtractos, new List<ExtractoCliente> { impagado }.AsQueryable());
            ComoUsuario(Constantes.GruposSeguridad.ADMINISTRACION);

            var resultado = await controller.PutExtractoCliente(new ExtractoClienteDTO
            {
                id = 77,
                vencimiento = DateTime.Today,
                ccc = "1",
                estado = "",
                formaPago = "RCB"
            });

            Assert.IsInstanceOfType(resultado, typeof(System.Web.Http.Results.BadRequestErrorMessageResult));
            StringAssert.Contains(((System.Web.Http.Results.BadRequestErrorMessageResult)resultado).Message, "impagado");
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async System.Threading.Tasks.Task Put_PonerCccAUnApunteNormal_Guarda()
        {
            var factura = Crear("1", "9471", Constantes.ExtractosCliente.TiposApunte.FACTURA, DateTime.Today);
            factura.Nº_Orden = 78;
            factura.FechaVto = DateTime.Today;
            factura.Estado = "";
            factura.FormaPago = "RCB";
            ConfigurarFakeDbSet(fakeExtractos, new List<ExtractoCliente> { factura }.AsQueryable());
            ComoUsuario(Constantes.GruposSeguridad.ADMINISTRACION);

            var resultado = await controller.PutExtractoCliente(new ExtractoClienteDTO
            {
                id = 78,
                vencimiento = DateTime.Today,
                ccc = "1",
                estado = "",
                formaPago = "RCB"
            });

            Assert.IsInstanceOfType(resultado, typeof(System.Web.Http.Results.StatusCodeResult));
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
        }

        // ----- PutExtractoCliente: permisos y solo lo que cambia (Nesto#644, hallazgo 8) -----

        private ExtractoCliente EfectoGuardado(int numeroOrden)
        {
            var efecto = Crear("1", "9471", Constantes.ExtractosCliente.TiposApunte.FACTURA, new DateTime(2026, 10, 1));
            efecto.Nº_Orden = numeroOrden;
            efecto.FechaVto = new DateTime(2026, 11, 30);
            efecto.CCC = "1   ";
            efecto.Estado = null;
            efecto.FormaPago = "RCB  ";
            ConfigurarFakeDbSet(fakeExtractos, new List<ExtractoCliente> { efecto }.AsQueryable());
            return efecto;
        }

        private static ExtractoClienteDTO ComoLoEnsenaNesto(int numeroOrden, string estado) => new ExtractoClienteDTO
        {
            id = numeroOrden,
            vencimiento = new DateTime(2026, 11, 30),
            ccc = "1",
            estado = estado,
            formaPago = "RCB",
            usuario = @"NUEVAVISION\Alguien"
        };

        [TestMethod]
        public async System.Threading.Tasks.Task Put_SinUsuario_Devuelve403SinGuardar()
        {
            var efecto = EfectoGuardado(80);

            var resultado = await controller.PutExtractoCliente(ComoLoEnsenaNesto(80, "RETENIDO"));

            var contenido = resultado as System.Web.Http.Results.NegotiatedContentResult<string>;
            Assert.IsNotNull(contenido, "Sin usuario: 403 con motivo");
            Assert.AreEqual(System.Net.HttpStatusCode.Forbidden, contenido.StatusCode);
            StringAssert.Contains(contenido.Content, "Administración");
            Assert.IsNull(efecto.Estado, "No se toca el efecto");
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async System.Threading.Tasks.Task Put_UsuarioSinGrupoDeAdministracion_Devuelve403SinGuardar()
        {
            var efecto = EfectoGuardado(81);
            ComoUsuario(Constantes.GruposSeguridad.ALMACEN);

            var resultado = await controller.PutExtractoCliente(ComoLoEnsenaNesto(81, "RETENIDO"));

            Assert.AreEqual(System.Net.HttpStatusCode.Forbidden, ((System.Web.Http.Results.NegotiatedContentResult<string>)resultado).StatusCode);
            Assert.IsNull(efecto.Estado, "No se toca el efecto");
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async System.Threading.Tasks.Task Put_AdministracionConDominio_Guarda()
        {
            var efecto = EfectoGuardado(82);
            ComoUsuario(@"NUEVAVISION\" + Constantes.GruposSeguridad.ADMINISTRACION);

            var resultado = await controller.PutExtractoCliente(ComoLoEnsenaNesto(82, "retenido"));

            Assert.IsInstanceOfType(resultado, typeof(System.Web.Http.Results.StatusCodeResult));
            Assert.AreEqual("RETENIDO", efecto.Estado);
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void PuedeModificarEfecto_AdministracionDireccionEInformatica()
        {
            foreach (string grupo in new[] { Constantes.GruposSeguridad.ADMINISTRACION, Constantes.GruposSeguridad.DIRECCION, Constantes.GruposSeguridad.INFORMATICA })
            {
                Assert.IsTrue(ExtractosClienteController.PuedeModificarEfecto(Principal(grupo)), grupo);
            }
            Assert.IsFalse(ExtractosClienteController.PuedeModificarEfecto(Principal(Constantes.GruposSeguridad.ALMACEN)));
            Assert.IsFalse(ExtractosClienteController.PuedeModificarEfecto(null));
        }

        [TestMethod]
        public async System.Threading.Tasks.Task Put_SoloCambiaElEstado_NoReescribeLoQueNoHaCambiado()
        {
            // Lo guardado lleva relleno (CCC «1   », forma de pago «RCB  »); Nesto lo enseña recortado. Antes se reescribía todo.
            var efecto = EfectoGuardado(83);
            ComoUsuario(Constantes.GruposSeguridad.ADMINISTRACION);

            var resultado = await controller.PutExtractoCliente(ComoLoEnsenaNesto(83, "RETENIDO"));

            Assert.IsInstanceOfType(resultado, typeof(System.Web.Http.Results.StatusCodeResult));
            Assert.AreEqual("RETENIDO", efecto.Estado);
            Assert.AreEqual("1   ", efecto.CCC, "El CCC no se toca");
            Assert.AreEqual("RCB  ", efecto.FormaPago, "La forma de pago no se toca");
            Assert.AreEqual(new DateTime(2026, 11, 30), efecto.FechaVto);
        }

        [TestMethod]
        public async System.Threading.Tasks.Task Put_SinNingunCambioReal_Devuelve400SinGuardar()
        {
            var efecto = EfectoGuardado(84);
            ComoUsuario(Constantes.GruposSeguridad.ADMINISTRACION);

            var resultado = await controller.PutExtractoCliente(ComoLoEnsenaNesto(84, ""));

            Assert.IsInstanceOfType(resultado, typeof(System.Web.Http.Results.BadRequestErrorMessageResult));
            StringAssert.Contains(((System.Web.Http.Results.BadRequestErrorMessageResult)resultado).Message, "No hay ningún cambio");
            Assert.IsNull(efecto.Estado, "Un estado vacío frente a null no es un cambio");
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public void CambiaVencimiento_SinFechaVtoYConLaFechaDelApunte_NoEsCambio()
        {
            var fecha = new DateTime(2026, 10, 1);
            Assert.IsFalse(ExtractosClienteController.CambiaVencimiento(null, fecha, fecha));
            Assert.IsFalse(ExtractosClienteController.CambiaVencimiento(fecha, fecha, fecha));
            Assert.IsTrue(ExtractosClienteController.CambiaVencimiento(null, fecha, fecha.AddDays(30)));
            Assert.IsTrue(ExtractosClienteController.CambiaVencimiento(fecha, fecha, fecha.AddDays(1)));
        }

        [TestMethod]
        public void MismoTexto_SinRellenoNiMayusculasYNullIgualAVacio()
        {
            Assert.IsTrue(ExtractosClienteController.MismoTexto("RCB  ", "rcb"));
            Assert.IsTrue(ExtractosClienteController.MismoTexto(null, ""));
            Assert.IsTrue(ExtractosClienteController.MismoTexto("   ", null));
            Assert.IsFalse(ExtractosClienteController.MismoTexto("RCB", "EFC"));
        }

        private static System.Security.Claims.ClaimsPrincipal Principal(string grupo)
        {
            var identidad = new System.Security.Claims.ClaimsIdentity(new[]
            {
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, @"NUEVAVISION\Alguien"),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, grupo)
            }, "Bearer");
            return new System.Security.Claims.ClaimsPrincipal(identidad);
        }

        private void ComoUsuario(string grupo)
        {
            controller.RequestContext = new System.Web.Http.Controllers.HttpRequestContext { Principal = Principal(grupo) };
        }

        private static ExtractoCliente ConDeuda(ExtractoCliente extracto, int diasHastaVencimiento, decimal importePendiente)
        {
            extracto.FechaVto = DateTime.Today.AddDays(diasHastaVencimiento);
            extracto.ImportePdte = importePendiente;
            return extracto;
        }

        private static ExtractoCliente Crear(string empresa, string numero, string tipoApunte, DateTime fecha) =>
            new ExtractoCliente
            {
                Empresa = empresa,
                Número = numero,
                TipoApunte = tipoApunte,
                Fecha = fecha,
                Contacto = "0",
                Nº_Documento = "",
                Efecto = "",
                Concepto = "",
                Vendedor = "",
                CCC = "",
                Ruta = "",
                Estado = "",
                FormaPago = "",
                Delegación = "",
                FormaVenta = "",
                Usuario = ""
            };

        // ----- Sugerencia 1714 (17/12/26): «Ver también los liquidados» -----

        private List<ExtractoCliente> PendienteYLiquidados()
        {
            ExtractoCliente pendiente = Crear("1", "39346", "1", new DateTime(2026, 12, 1));
            pendiente.Nº_Orden = 10;
            pendiente.ImportePdte = 50m;
            ExtractoCliente liquidadoReciente = Crear("1", "39346", "1", new DateTime(2026, 11, 20));
            liquidadoReciente.Nº_Orden = 11;
            liquidadoReciente.Importe = 30m;
            ExtractoCliente liquidadoViejo = Crear("1", "39346", "1", new DateTime(2026, 8, 1));
            liquidadoViejo.Nº_Orden = 12;
            ExtractoCliente liquidadoEmpresa4 = Crear("4", "39346", "1", new DateTime(2026, 12, 2));
            liquidadoEmpresa4.Nº_Orden = 13;
            ExtractoCliente liquidadoDeudaVencida = Crear("1", "39346", "1", new DateTime(2026, 12, 3));
            liquidadoDeudaVencida.Nº_Orden = 14;
            liquidadoDeudaVencida.Estado = Constantes.ExtractosCliente.Estados.DEUDA_VENCIDA;
            return new List<ExtractoCliente> { pendiente, liquidadoReciente, liquidadoViejo, liquidadoEmpresa4, liquidadoDeudaVencida };
        }

        private void ComoEmpleado()
        {
            var identidad = new System.Security.Claims.ClaimsIdentity("Bearer");
            identidad.AddClaim(new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, "NUEVAVISION\\Laura"));
            controller.User = new System.Security.Claims.ClaimsPrincipal(identidad);
            controller.Hoy = () => new DateTime(2026, 12, 17);
        }

        [TestMethod]
        public void GetExtractosCliente_Pendiente_SinIncluirLiquidados_ComoSiempre()
        {
            ConfigurarFakeDbSet(fakeExtractos, PendienteYLiquidados().AsQueryable());
            ComoEmpleado();

            CollectionAssert.AreEqual(new[] { 10 }, controller.GetExtractosCliente("39346").Select(e => e.id).ToList());
            CollectionAssert.AreEqual(new[] { 10 }, controller.GetExtractosCliente("39346", false, false, new DateTime(2026, 1, 1)).Select(e => e.id).ToList(),
                "La fecha sola no cambia nada");
        }

        [TestMethod]
        public void GetExtractosCliente_ConLiquidados_PorDefectoTresMesesDetrasDeLosPendientes_SinEmpresa4NiDeudaVencida()
        {
            ConfigurarFakeDbSet(fakeExtractos, PendienteYLiquidados().AsQueryable());
            ComoEmpleado();

            List<ExtractoClienteDTO> r = controller.GetExtractosCliente("39346", incluirLiquidados: true).ToList();

            CollectionAssert.AreEqual(new[] { 10, 11 }, r.Select(e => e.id).ToList(), "Desde el 17/09: el del 01/08 no; empresa 4 y deuda vencida, como en lo pendiente");
            Assert.AreEqual(0m, r.Single(e => e.id == 11).importePendiente);
        }

        [TestMethod]
        public void GetExtractosCliente_ConLiquidados_DesdeLaFechaPedida()
        {
            ConfigurarFakeDbSet(fakeExtractos, PendienteYLiquidados().AsQueryable());
            ComoEmpleado();

            CollectionAssert.AreEqual(new[] { 10, 11, 12 },
                controller.GetExtractosCliente("39346", incluirLiquidados: true, liquidadosDesde: new DateTime(2026, 7, 1)).Select(e => e.id).ToList());
        }

        [TestMethod]
        public void GetExtractosCliente_ConLiquidados_TokenDeClienteDeLaTiendaOSinToken_ComoSiempre()
        {
            ConfigurarFakeDbSet(fakeExtractos, PendienteYLiquidados().AsQueryable());
            controller.Hoy = () => new DateTime(2026, 12, 17);
            var identidad = new System.Security.Claims.ClaimsIdentity("Bearer");
            identidad.AddClaim(new System.Security.Claims.Claim("cliente", "39346"));
            controller.User = new System.Security.Claims.ClaimsPrincipal(identidad);

            CollectionAssert.AreEqual(new[] { 10 }, controller.GetExtractosCliente("39346", incluirLiquidados: true).Select(e => e.id).ToList());

            controller.User = null;
            CollectionAssert.AreEqual(new[] { 10 }, controller.GetExtractosCliente("39346", incluirLiquidados: true).Select(e => e.id).ToList());
        }

        [TestMethod]
        public void ReglaExtractoLiquidados_PorDefectoTresMeses_ComoMucho24YNuncaDespuesDeHoy()
        {
            DateTime hoy = new DateTime(2026, 12, 17, 10, 30, 0);
            Assert.AreEqual(new DateTime(2026, 9, 17), NestoAPI.Infraestructure.ExtractosCliente.ReglaExtractoLiquidados.Desde(null, hoy));
            Assert.AreEqual(new DateTime(2026, 1, 5), NestoAPI.Infraestructure.ExtractosCliente.ReglaExtractoLiquidados.Desde(new DateTime(2026, 1, 5, 8, 0, 0), hoy));
            Assert.AreEqual(new DateTime(2024, 12, 17), NestoAPI.Infraestructure.ExtractosCliente.ReglaExtractoLiquidados.Desde(new DateTime(2020, 1, 1), hoy));
            Assert.AreEqual(new DateTime(2026, 12, 17), NestoAPI.Infraestructure.ExtractosCliente.ReglaExtractoLiquidados.Desde(new DateTime(2027, 3, 1), hoy));
        }

        private void ConfigurarFakeDbSet<T>(DbSet<T> fakeDbSet, IQueryable<T> data) where T : class
        {
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeDbSet).GetAsyncEnumerator())
                .Returns(new TestDbAsyncEnumerator<T>(data.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Provider)
                .Returns(new TestDbAsyncQueryProvider<T>(data.Provider));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).GetEnumerator()).Returns(data.GetEnumerator());
        }
    }
}
