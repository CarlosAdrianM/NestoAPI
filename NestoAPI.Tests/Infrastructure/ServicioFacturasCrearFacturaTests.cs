using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using NestoAPI.Tests.Helpers;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure
{
    [TestClass]
    public class ServicioFacturasCrearFacturaTests
    {
        private NVEntities db;
        private DbSet<CabPedidoVta> fakePedidos;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            fakePedidos = A.Fake<DbSet<CabPedidoVta>>(o => o.Implements<IQueryable<CabPedidoVta>>().Implements<IDbAsyncEnumerable<CabPedidoVta>>());
            A.CallTo(() => db.CabPedidoVtas).Returns(fakePedidos);
            A.CallTo(() => fakePedidos.Include(A<string>.Ignored)).Returns(fakePedidos);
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

        [TestMethod]
        public async Task CrearFactura_PedidoFDM_NoAgrupada_RetornaPeriodoFacturacionSinFacturar()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Vendedor = "NV",
                Nº_Cliente = "15191",
                Número = 100,
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES,
                Agrupada = false,
                LinPedidoVtas = new List<LinPedidoVta>()
            };

            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var servicio = new ServicioFacturas(db);

            // Act
            CrearFacturaResponseDTO resultado = await servicio.CrearFactura("1", 100, "test");

            // Assert
            Assert.AreEqual(Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES, resultado.NumeroFactura);
            Assert.AreEqual("1", resultado.Empresa);
            Assert.AreEqual(100, resultado.NumeroPedido);
        }

        [TestMethod]
        public async Task CrearFactura_PedidoFDM_Agrupada_NoBloqueaYContinuaFacturacion()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Vendedor = "NV",
                Nº_Cliente = "15191",
                Número = 200,
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES,
                Agrupada = true,
                IVA = null, // Sin IVA para que falle despues del check FDM
                LinPedidoVtas = new List<LinPedidoVta> { LineaAlbaran() }
            };

            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var servicio = new ServicioFacturas(db);

            // Act & Assert
            // Si Agrupada=true, el metodo NO retorna el periodo FDM sino que continua
            // y lanza FacturacionException por falta de IVA (siguiente validacion)
            var ex = await Assert.ThrowsExceptionAsync<FacturacionException>(
                () => servicio.CrearFactura("1", 200, "test"));
            Assert.IsTrue(ex.Message.Contains("IVA"));
        }

        // NestoAPI#304: el CCC de la cabecera debe existir en la tabla CCC para
        // (empresa, cliente, contacto); si no, el SP revienta con FK_CabFacturaVta_CCC.

        [TestMethod]
        public async Task CrearFactura_CCCInexistente_LanzaAntesDeLlamarAlSPConMensajeClaro()
        {
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Vendedor = "NV",
                Número = 922300,
                Nº_Cliente = "15191",
                Contacto = "0",
                CCC = "3",
                IVA = "G21",
                LinPedidoVtas = new List<LinPedidoVta> { LineaAlbaran() }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            ConfigurarFakeCCCs(new List<CCC>()); // la cuenta 3 ya no existe

            var servicio = new ServicioFacturas(db);

            var ex = await Assert.ThrowsExceptionAsync<FacturacionException>(
                () => servicio.CrearFactura("1", 922300, "test"));
            StringAssert.Contains(ex.Message, "cuenta bancaria");
            StringAssert.Contains(ex.Message, "922300");
            StringAssert.Contains(ex.Message, "'3'");
        }

        [TestMethod]
        public async Task CrearFactura_CCCExistente_NoLanzaLaValidacionDeCCC()
        {
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Vendedor = "NV",
                Número = 922301,
                Nº_Cliente = "15191",
                Contacto = "0",
                CCC = "3",
                IVA = "G21",
                LinPedidoVtas = new List<LinPedidoVta> { LineaAlbaran() }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            ConfigurarFakeCCCs(new List<CCC>
            {
                new CCC { Empresa = "1", Cliente = "15191", Contacto = "0", Número = "3" }
            });

            var servicio = new ServicioFacturas(db);

            // Con el CCC válido, el flujo pasa la validación y falla más adelante (fakes sin SP);
            // lo que importa es que NO sea el error de cuenta bancaria.
            try
            {
                _ = await servicio.CrearFactura("1", 922301, "test");
            }
            catch (System.Exception ex)
            {
                Assert.IsFalse(ex.Message.Contains("cuenta bancaria"),
                    $"No debía lanzar la validación de CCC: {ex.Message}");
            }
        }

        [TestMethod]
        public async Task CrearFactura_CCCInexistenteParaElContactoDeCobro_LanzaAntesDeLlamarAlSP()
        {
            // NestoAPI#373: los EFECTOS de cartera se insertan con el contacto de COBRO
            // (@ContactoCobro+@CCC en prdCrearFacturaVta). Un CCC que solo existe para el
            // contacto de envío pasaba la validación de #304 y el SP reventaba con
            // FK_ExtractoCliente_CCC (cliente 40652, ELMAH 28/07/26).
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Vendedor = "NV",
                Número = 922303,
                Nº_Cliente = "40652",
                Contacto = "2",
                ContactoCobro = "0",
                CCC = "1",
                IVA = "G21",
                LinPedidoVtas = new List<LinPedidoVta> { LineaAlbaran() }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            ConfigurarFakeCCCs(new List<CCC>
            {
                // La cuenta existe para el contacto de envío (2) pero NO para el de cobro (0)
                new CCC { Empresa = "1", Cliente = "40652", Contacto = "2", Número = "1" }
            });

            var servicio = new ServicioFacturas(db);

            var ex = await Assert.ThrowsExceptionAsync<FacturacionException>(
                () => servicio.CrearFactura("1", 922303, "test"));
            StringAssert.Contains(ex.Message, "cuenta bancaria");
            StringAssert.Contains(ex.Message, "40652/0");
        }

        [TestMethod]
        public async Task CrearFactura_SinCCC_NoValidaCuentaBancaria()
        {
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Vendedor = "NV",
                Número = 922302,
                Nº_Cliente = "15191",
                Contacto = "0",
                CCC = null, // pedido sin cuenta (p. ej. transferencia)
                IVA = "G21",
                LinPedidoVtas = new List<LinPedidoVta> { LineaAlbaran() }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            ConfigurarFakeCCCs(new List<CCC>());

            var servicio = new ServicioFacturas(db);

            try
            {
                _ = await servicio.CrearFactura("1", 922302, "test");
            }
            catch (System.Exception ex)
            {
                Assert.IsFalse(ex.Message.Contains("cuenta bancaria"),
                    $"Sin CCC no hay nada que validar: {ex.Message}");
            }
        }

        private void ConfigurarFakeCCCs(List<CCC> cccs)
        {
            var fakeCCCs = A.Fake<DbSet<CCC>>(o => o.Implements<IQueryable<CCC>>().Implements<IDbAsyncEnumerable<CCC>>());
            A.CallTo(() => db.CCCs).Returns(fakeCCCs);
            ConfigurarFakeDbSet(fakeCCCs, cccs.AsQueryable());
        }

        [TestMethod]
        public async Task CrearFactura_RutaInexistente_LanzaAntesDeLlamarAlSP()
        {
            // NestoAPI#276: si la ruta del pedido no existe en Rutas, el SP prdCrearFacturaVta fallaría al
            // insertar el apunte en ExtractoCliente (FK_ExtractoCliente_Rutas) dejando el @@TRANCOUNT
            // descuadrado. Debemos cortar antes con un mensaje claro sobre la ruta.
            var pedido = new CabPedidoVta
            {
                Empresa = "2",
                Vendedor = "NV",
                Nº_Cliente = "15191",
                Número = 400,
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL,
                Agrupada = false,
                IVA = "G", // con IVA, para pasar la validación de IVA y llegar a la de ruta
                Ruta = "16 ", // ruta que NO existe en Rutas
                LinPedidoVtas = new List<LinPedidoVta> { LineaAlbaran() }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            // db.Rutas vacío -> la ruta "16" no existe
            var fakeRutas = A.Fake<DbSet<Ruta>>(o => o.Implements<IQueryable<Ruta>>().Implements<IDbAsyncEnumerable<Ruta>>());
            ConfigurarFakeDbSet(fakeRutas, new List<Ruta>().AsQueryable());
            A.CallTo(() => db.Rutas).Returns(fakeRutas);

            var servicio = new ServicioFacturas(db);

            var ex = await Assert.ThrowsExceptionAsync<FacturacionException>(
                () => servicio.CrearFactura("2", 400, "test"));
            Assert.IsTrue(ex.Message.Contains("ruta"), $"El mensaje debe mencionar la ruta. Actual: {ex.Message}");
            Assert.IsTrue(ex.Message.Contains("16"), "El mensaje debe indicar la ruta problemática.");
        }

        [TestMethod]
        public async Task CrearFactura_PedidoNormal_NoAgrupada_NoBloqueaPorFDM()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Vendedor = "NV",
                Nº_Cliente = "15191",
                Número = 300,
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL,
                Agrupada = false,
                IVA = null, // Sin IVA para que falle despues del check FDM
                LinPedidoVtas = new List<LinPedidoVta> { LineaAlbaran() }
            };

            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var servicio = new ServicioFacturas(db);

            // Act & Assert
            // Un pedido NRM no se bloquea por FDM, continua y falla por IVA
            var ex = await Assert.ThrowsExceptionAsync<FacturacionException>(
                () => servicio.CrearFactura("1", 300, "test"));
            Assert.IsTrue(ex.Message.Contains("IVA"));
        }

        [TestMethod]
        public async Task CrearFactura_LineaVivaSinVistoBueno_LoPoneATrueAntesDelSP()
        {
            // NestoAPI#338 (caso 922687): el SP rechaza el pedido entero si alguna línea viva no
            // tiene el visto bueno, bloqueando ventas de mostrador (el POST fuerza vistoBueno=true
            // desde #45, pero el PUT no y una ampliación puede grabar líneas a false). Al facturar
            // se pone a true ANTES de llamar al SP. Las líneas ya facturadas no se tocan.
            var lineaViva = new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.EN_CURSO, VtoBueno = false };
            var lineaPendiente = new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.PENDIENTE, VtoBueno = false };
            var lineaYaFacturada = new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.FACTURA, VtoBueno = false };
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Vendedor = "NV",
                Nº_Cliente = "15191",
                Número = 922687,
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL,
                Agrupada = false,
                IVA = "G21",
                CCC = null,  // sin CCC ni ruta para pasar las validaciones previas
                Ruta = null,
                LinPedidoVtas = new List<LinPedidoVta> { lineaViva, lineaPendiente, lineaYaFacturada, LineaAlbaran() }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var servicio = new ServicioFacturas(db);

            // El flujo acaba fallando más adelante (fakes sin SP); lo que importa es el estado
            // en que quedaron las líneas ANTES de la llamada al SP.
            try
            {
                _ = await servicio.CrearFactura("1", 922687, "test");
            }
            catch (System.Exception) { }

            Assert.IsTrue(lineaViva.VtoBueno, "La línea en curso debe recibir el visto bueno al facturar");
            Assert.IsTrue(lineaPendiente.VtoBueno, "La línea pendiente debe recibir el visto bueno al facturar");
            Assert.IsFalse(lineaYaFacturada.VtoBueno, "Las líneas ya facturadas no se tocan");
        }

        [TestMethod]
        public async Task CrearFactura_NifIncorrectoConRetencionEncendidaYAlbaranHecho_NoSeFrena()
        {
            // Carlos 16/12/26: el freno va ANTES (pedido retenido, albarán y etiqueta frenados). Con el albarán hecho el paquete ya ha
            // salido: se factura y se avisa (antes Verifactu:BloquearNifIncorrecto frenaba la factura y el albarán se quedaba sin ella).
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Vendedor = "NV",
                Número = 922700,
                Nº_Cliente = "30676",
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL,
                IVA = "G21",
                LinPedidoVtas = new List<LinPedidoVta> { LineaAlbaran() }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var validacionNif = A.Fake<NestoAPI.Infraestructure.Clientes.IServicioValidacionNif>();
            _ = A.CallTo(() => validacionNif.ValidarPrincipal(A<string>.Ignored, A<string>.Ignored))
                .Returns(new NestoAPI.Infraestructure.Clientes.ResultadoValidacionNif
                {
                    Estado = NestoAPI.Infraestructure.Clientes.EstadoValidacionNif.Incorrecto,
                    Nif = "90021192",
                    ResultadoAeat = "NO IDENTIFICADO"
                });
            var servicio = new ServicioFacturas(db, null, servicioValidacionNif: validacionNif);

            System.Func<bool> original = ServicioFacturas.RetencionNifEncendida;
            try
            {
                ServicioFacturas.RetencionNifEncendida = () => true;
                // El flujo sigue (y acaba fallando más adelante por los fakes sin SP); lo que importa es que NO sea el freno del NIF.
                try
                {
                    _ = await servicio.CrearFactura("1", 922700, "test");
                }
                catch (System.Exception ex)
                {
                    Assert.IsFalse(ex.Message.Contains("censo de la AEAT"), $"Con el albarán hecho el NIF incorrecto no frena la factura: {ex.Message}");
                }
            }
            finally
            {
                ServicioFacturas.RetencionNifEncendida = original;
            }
        }

        [TestMethod]
        public async Task CrearFactura_NifIncorrectoConFlagApagado_NoBloquea()
        {
            // Con la retención por NIF apagada: se factura igualmente, solo con avisos.
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Vendedor = "NV",
                Número = 922701,
                Nº_Cliente = "30676",
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL,
                IVA = "G21",
                LinPedidoVtas = new List<LinPedidoVta> { LineaAlbaran() }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var validacionNif = A.Fake<NestoAPI.Infraestructure.Clientes.IServicioValidacionNif>();
            _ = A.CallTo(() => validacionNif.ValidarPrincipal(A<string>.Ignored, A<string>.Ignored))
                .Returns(new NestoAPI.Infraestructure.Clientes.ResultadoValidacionNif
                {
                    Estado = NestoAPI.Infraestructure.Clientes.EstadoValidacionNif.Incorrecto,
                    Nif = "90021192"
                });
            var servicio = new ServicioFacturas(db, null, servicioValidacionNif: validacionNif);

            // El flujo sigue (y acaba fallando más adelante por los fakes sin SP); lo que
            // importa es que NO sea el bloqueo del NIF.
            try
            {
                _ = await servicio.CrearFactura("1", 922701, "test");
            }
            catch (System.Exception ex)
            {
                Assert.IsFalse(ex.Message.Contains("censo de la AEAT"),
                    $"Con el flag apagado el NIF incorrecto no debe bloquear: {ex.Message}");
            }
        }
        // ----- NestoAPI#794: validar el pedido antes de llamar a prdCrearFacturaVta -----

        private static LinPedidoVta LineaAlbaran()
        {
            return new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.ALBARAN, VtoBueno = true, Cantidad = 1, Precio = 10, Bruto = 10 };
        }

        private void ConfigurarFakeLineas(List<LinPedidoVta> lineas)
        {
            var fakeLineas = A.Fake<DbSet<LinPedidoVta>>(o => o.Implements<IQueryable<LinPedidoVta>>().Implements<IDbAsyncEnumerable<LinPedidoVta>>());
            A.CallTo(() => db.LinPedidoVtas).Returns(fakeLineas);
            ConfigurarFakeDbSet(fakeLineas, lineas.AsQueryable());
        }

        /// <summary>El servicio con el SP y el recálculo sustituidos: apunta si se llama al SP.</summary>
        private ServicioFacturas ServicioQueApuntaElSP(List<int> llamadasAlSP)
        {
            return new ServicioFacturas(db)
            {
                ClienteExigeSuPedido = (e, c) => false,
                RecalculoPreventivoLineas = _ => Task.FromResult(false),
                ProcedimientoCrearFacturaVta = (e, p, u) =>
                {
                    llamadasAlSP.Add(p);
                    throw new System.InvalidOperationException("SP falso: aquí se para el test");
                }
            };
        }

        [TestMethod]
        public async Task CrearFactura_PedidoInexistente_400SinLlamarAlSP()
        {
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta>().AsQueryable());
            var llamadas = new List<int>();

            var ex = await Assert.ThrowsExceptionAsync<FacturacionException>(
                () => ServicioQueApuntaElSP(llamadas).CrearFactura("1", 929999, "test"));

            Assert.AreEqual("El pedido 929999 no existe en la empresa 1", ex.Message);
            Assert.AreEqual(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
            Assert.AreEqual(0, llamadas.Count);
        }

        [TestMethod]
        public async Task CrearFactura_CabeceraVaciaSinClienteNiVendedor_400SinLlamarAlSP()
        {
            // Caso de Paloma (03/11/26): la cabecera 929448 sin cliente ni vendedor; el SP reventaba con
            // «No se puede insertar el valor NULL en la columna 'Vendedor'».
            var pedido = new CabPedidoVta { Empresa = "1", Número = 929448, IVA = "G21", LinPedidoVtas = new List<LinPedidoVta>() };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            var llamadas = new List<int>();

            var ex = await Assert.ThrowsExceptionAsync<FacturacionException>(
                () => ServicioQueApuntaElSP(llamadas).CrearFactura("1", 929448, "test"));

            Assert.AreEqual("El pedido 929448 no tiene cliente", ex.Message);
            Assert.AreEqual(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
            Assert.AreEqual(0, llamadas.Count);
        }

        [TestMethod]
        public async Task CrearFactura_SinVendedorEnLaCabecera_400SinLlamarAlSP_813()
        {
            // NestoAPI#813 (antes #794 decía «El pedido X no tiene vendedor»): se dice qué hacer y no se toca el pedido (Carlos 04/11).
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 929448,
                Nº_Cliente = "15191",
                Contacto = "0",
                Vendedor = "   ",
                IVA = "G21",
                LinPedidoVtas = new List<LinPedidoVta> { LineaAlbaran() }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            var llamadas = new List<int>();
            var fijados = new List<string>();
            ServicioFacturas servicio = ServicioQueApuntaElSP(llamadas);
            servicio.GuardiaVendedor = GuardiaVendedor(pedido, fijados);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(
                () => servicio.CrearFactura("1", 929448, "test"));

            Assert.AreEqual("El pedido 929448 del cliente 15191 no tiene vendedor: póngaselo en el pedido antes de albaranar o facturar", ex.Message);
            Assert.AreEqual(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
            Assert.AreEqual(0, llamadas.Count);
            Assert.AreEqual(0, fijados.Count);
        }

        [TestMethod]
        public async Task CrearFactura_SinVendedorEnLaCabecera_400AunqueLaFichaLoTenga_Paloma03Nov()
        {
            // Carlos 04/11/26: no se toma el de la ficha ni se escribe en el pedido; que lo pongan a mano.
            var pedido = new CabPedidoVta
            {
                Empresa = "3",
                Número = 929429,
                Nº_Cliente = "9057",
                Contacto = "0",
                Vendedor = null,
                IVA = "G21",
                LinPedidoVtas = new List<LinPedidoVta> { LineaAlbaran() }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            var llamadas = new List<int>();
            var fijados = new List<string>();
            ServicioFacturas servicio = ServicioQueApuntaElSP(llamadas);
            servicio.GuardiaVendedor = GuardiaVendedor(pedido, fijados);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.CrearFactura("3", 929429, "test"));

            Assert.AreEqual("El pedido 929429 del cliente 9057 no tiene vendedor: póngaselo en el pedido antes de albaranar o facturar", ex.Message);
            Assert.IsNull(pedido.Vendedor, "el pedido no se toca");
            Assert.AreEqual(0, fijados.Count);
            Assert.AreEqual(0, llamadas.Count);
        }

        private static NestoAPI.Infraestructure.PedidosVenta.VendedorParaFacturar GuardiaVendedor(CabPedidoVta pedido, List<string> fijados)
        {
            return new NestoAPI.Infraestructure.PedidosVenta.VendedorParaFacturar(
                (e, p) => Task.FromResult(new NestoAPI.Infraestructure.PedidosVenta.VendedoresPedidoYCliente
                {
                    Cliente = pedido.Nº_Cliente,
                    Contacto = pedido.Contacto,
                    VendedorPedido = pedido.Vendedor
                }));
        }

        [TestMethod]
        public async Task CrearFactura_SinLineasEnAlbaran_400SinLlamarAlSP()
        {
            // Solo en curso y pendiente (el SP solo factura estado 2) y tampoco en la BD.
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 929448,
                Nº_Cliente = "15191",
                Contacto = "0",
                Vendedor = "NV",
                IVA = "G21",
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.EN_CURSO, VtoBueno = true },
                    new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.PENDIENTE, VtoBueno = true }
                }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            ConfigurarFakeLineas(new List<LinPedidoVta>(pedido.LinPedidoVtas.Select(l => { l.Empresa = "1"; l.Número = 929448; return l; })));
            var llamadas = new List<int>();

            var ex = await Assert.ThrowsExceptionAsync<FacturacionException>(
                () => ServicioQueApuntaElSP(llamadas).CrearFactura("1", 929448, "test"));

            Assert.AreEqual("El pedido 929448 no tiene líneas que facturar", ex.Message);
            Assert.AreEqual(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
            Assert.AreEqual(0, llamadas.Count);
        }

        [TestMethod]
        public async Task CrearFactura_LineasCargadasAntesDelAlbaran_MiraLaBDYLlamaAlSP()
        {
            // Contexto compartido (rutas, copia de pedidos): en memoria la línea sigue en curso, pero prdCrearAlbaránVta
            // ya la ha pasado a albarán en la BD.
            var enMemoria = new LinPedidoVta { Empresa = "1", Número = 929500, Estado = Constantes.EstadosLineaVenta.EN_CURSO, VtoBueno = true };
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 929500,
                Nº_Cliente = "15191",
                Contacto = "0",
                Vendedor = "NV",
                IVA = "G21",
                LinPedidoVtas = new List<LinPedidoVta> { enMemoria }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            ConfigurarFakeLineas(new List<LinPedidoVta>
            {
                new LinPedidoVta { Empresa = "1", Número = 929500, Estado = Constantes.EstadosLineaVenta.ALBARAN }
            });
            var llamadas = new List<int>();

            _ = await Assert.ThrowsExceptionAsync<FacturacionException>(
                () => ServicioQueApuntaElSP(llamadas).CrearFactura("1", 929500, "test"));

            CollectionAssert.AreEqual(new[] { 929500 }, llamadas);
        }

        [TestMethod]
        public async Task CrearFactura_PedidoNormal_LlamaAlSP()
        {
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 929501,
                Nº_Cliente = "15191",
                Contacto = "0",
                Vendedor = "NV",
                IVA = "G21",
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL,
                LinPedidoVtas = new List<LinPedidoVta> { LineaAlbaran() }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            var llamadas = new List<int>();

            var ex = await Assert.ThrowsExceptionAsync<FacturacionException>(
                () => ServicioQueApuntaElSP(llamadas).CrearFactura("1", 929501, "test"));

            CollectionAssert.AreEqual(new[] { 929501 }, llamadas, "pasa las validaciones y llama al SP");
            StringAssert.Contains(ex.Message, "929501");
        }

        // NestoAPI#915 (01/12/26): con «Al completar el pedido» (MantenerJunto) y líneas sin albarán, prdCrearFacturaVta dice
        // «[WARNING] No se puede facturar porque tiene marcado el servir junto…» y así le llegaba al usuario. «Servir junto» es otra
        // casilla (el modo de servicio): lo que bloquea es el modo de facturación.
        [TestMethod]
        public async Task CrearFactura_AlCompletarConLineasSinAlbaran_ElMensajeHablaDelModoDeFacturacion_915()
        {
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 929502,
                Nº_Cliente = "15191",
                Contacto = "0",
                Vendedor = "NV",
                IVA = "G21",
                MantenerJunto = true,
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    LineaAlbaran(),
                    new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.EN_CURSO, VtoBueno = true },
                    new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.PENDIENTE, VtoBueno = true }
                }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            var servicio = new ServicioFacturas(db)
            {
                ClienteExigeSuPedido = (e, c) => false,
                RecalculoPreventivoLineas = _ => Task.FromResult(false),
                ProcedimientoCrearFacturaVta = (e, p, u) => throw SqlExceptionFalsa(
                    "[WARNING] No se puede facturar porque tiene marcado el servir junto y hay líneas que no tienen el albarán creado"),
                // Carlos 01/12/26: el camino real (sin permiso de «Facturar lo servido» y con los plazos de la ficha)
                PermisoFacturarLoServido = u => false,
                PlazosSonDeLaFicha = p => true
            };

            var ex = await Assert.ThrowsExceptionAsync<FacturacionException>(() => servicio.CrearFactura("1", 929502, "test"));

            Assert.AreEqual("No se puede facturar todavía: el pedido está en modo de facturación «Al completar el pedido» y le quedan 2 líneas " +
                "sin albarán. Para facturar solo lo servido, cambie el modo de facturación a «Por entregas» o pídaselo a Facturación («Facturar lo servido»).", ex.Message);
            Assert.AreEqual(ReglaBloqueoModoFacturacion.CODIGO, ex.Context.ErrorCode);
            Assert.IsNull(ex.InnerException, "Sin el SqlException dentro: Facturar rutas encadena los mensajes internos");
            Assert.IsTrue(ex.IsWarning);
        }

        [TestMethod]
        public async Task CrearFactura_OtroErrorDelProcedimiento_SeQuedaComoEstaba_915()
        {
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 929503,
                Nº_Cliente = "15191",
                Contacto = "0",
                Vendedor = "NV",
                IVA = "G21",
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL,
                LinPedidoVtas = new List<LinPedidoVta> { LineaAlbaran() }
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            var servicio = new ServicioFacturas(db)
            {
                ClienteExigeSuPedido = (e, c) => false,
                RecalculoPreventivoLineas = _ => Task.FromResult(false),
                ProcedimientoCrearFacturaVta = (e, p, u) => throw SqlExceptionFalsa("Debe especificar un IVA")
            };

            var ex = await Assert.ThrowsExceptionAsync<FacturacionException>(() => servicio.CrearFactura("1", 929503, "test"));

            Assert.AreEqual("FACTURACION_STORED_PROCEDURE_ERROR", ex.Context.ErrorCode);
            StringAssert.Contains(ex.Message, "Debe especificar un IVA");
        }

        // Nesto#658 (03/12/26): un intento de factura que el procedimiento va a rechazar por «Al completar el pedido» ya no escribe
        // nada en el pedido antes (visto bueno, recálculo de líneas): cambiaba la RowVersion de las líneas sin cambiar quién ni cuándo,
        // y Nesto decía luego «modificado por <el último que lo editó>» y daba 409 al guardar.

        private CabPedidoVta PedidoAlCompletar(int numero)
        {
            return new CabPedidoVta
            {
                Empresa = "1",
                Número = numero,
                Nº_Cliente = "8518",
                Contacto = "2",
                Vendedor = "NV",
                IVA = "G21",
                MantenerJunto = true,
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    LineaAlbaran(),
                    new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.EN_CURSO, VtoBueno = false }
                }
            };
        }

        [TestMethod]
        public async Task CrearFactura_AlCompletarConLineasSinAlbaran_NoEscribeNadaEnElPedido_Nesto658()
        {
            CabPedidoVta pedido = PedidoAlCompletar(931867);
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            int recalculos = 0;
            var llamadasSP = new List<int>();
            var servicio = new ServicioFacturas(db)
            {
                ClienteExigeSuPedido = (e, c) => false,
                BloqueoAlCompletarEnBd = (e, p) => true,
                RecalculoPreventivoLineas = _ => { recalculos++; return Task.FromResult(true); },
                ProcedimientoCrearFacturaVta = (e, p, u) => { llamadasSP.Add(p); return Task.FromResult("NV1"); },
                PermisoFacturarLoServido = u => false,
                PlazosSonDeLaFicha = p => true
            };

            var ex = await Assert.ThrowsExceptionAsync<FacturacionException>(() => servicio.CrearFactura("1", 931867, "test"));

            Assert.AreEqual(ReglaBloqueoModoFacturacion.CODIGO, ex.Context.ErrorCode);
            Assert.AreEqual("No se puede facturar todavía: el pedido está en modo de facturación «Al completar el pedido» y le queda 1 línea " +
                "sin albarán. Para facturar solo lo servido, cambie el modo de facturación a «Por entregas» o pídaselo a Facturación («Facturar lo servido»).", ex.Message);
            Assert.IsTrue(ex.IsWarning);
            Assert.AreEqual(0, recalculos, "sin recálculo de líneas");
            Assert.AreEqual(0, llamadasSP.Count, "ni se llama al procedimiento");
            Assert.IsFalse(pedido.LinPedidoVtas.Last().VtoBueno, "sin visto bueno");
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            A.CallTo(() => db.SaveChanges()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task CrearFactura_SinBloqueoAlCompletar_RecalculaYLlamaAlSP_Nesto658()
        {
            // El recálculo antes de facturar (decisión documentada) sigue cuando la factura SÍ sale.
            CabPedidoVta pedido = PedidoAlCompletar(931868);
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            int recalculos = 0;
            var llamadasSP = new List<int>();
            var servicio = new ServicioFacturas(db)
            {
                ClienteExigeSuPedido = (e, c) => false,
                BloqueoAlCompletarEnBd = (e, p) => false,
                RecalculoPreventivoLineas = _ => { recalculos++; return Task.FromResult(false); },
                ProcedimientoCrearFacturaVta = (e, p, u) => { llamadasSP.Add(p); throw new System.InvalidOperationException("SP falso: aquí se para el test"); }
            };

            _ = await Assert.ThrowsExceptionAsync<FacturacionException>(() => servicio.CrearFactura("1", 931868, "test"));

            Assert.AreEqual(1, recalculos);
            CollectionAssert.AreEqual(new[] { 931868 }, llamadasSP);
            Assert.IsTrue(pedido.LinPedidoVtas.Last().VtoBueno, "el visto bueno de #338 se sigue dando cuando se va a facturar");
        }

        [TestMethod]
        public async Task CrearFactura_NoSePuedeLeerElBloqueo_SigueYDecideElProcedimiento_Nesto658()
        {
            CabPedidoVta pedido = PedidoAlCompletar(931869);
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            var llamadasSP = new List<int>();
            var servicio = new ServicioFacturas(db)
            {
                ClienteExigeSuPedido = (e, c) => false,
                BloqueoAlCompletarEnBd = (e, p) => throw new System.InvalidOperationException("BD caída"),
                RecalculoPreventivoLineas = _ => Task.FromResult(false),
                ProcedimientoCrearFacturaVta = (e, p, u) => { llamadasSP.Add(p); throw new System.InvalidOperationException("SP falso"); }
            };

            _ = await Assert.ThrowsExceptionAsync<FacturacionException>(() => servicio.CrearFactura("1", 931869, "test"));

            CollectionAssert.AreEqual(new[] { 931869 }, llamadasSP);
        }

        [TestMethod]
        public async Task CrearFactura_AlCompletarConLineasYaAlbaraneadasEnLaBD_NoBloquea_Nesto658()
        {
            // Contexto compartido (rutas): en memoria la línea sigue en curso, pero en la BD ya está en albarán. Manda la BD, como
            // en el procedimiento.
            CabPedidoVta pedido = PedidoAlCompletar(931870);
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            ConfigurarFakeLineas(new List<LinPedidoVta>
            {
                new LinPedidoVta { Empresa = "1", Número = 931870, Estado = Constantes.EstadosLineaVenta.ALBARAN },
                new LinPedidoVta { Empresa = "1", Número = 931870, Estado = Constantes.EstadosLineaVenta.ALBARAN }
            });
            var llamadasSP = new List<int>();
            var servicio = new ServicioFacturas(db)
            {
                ClienteExigeSuPedido = (e, c) => false,
                RecalculoPreventivoLineas = _ => Task.FromResult(false),
                ProcedimientoCrearFacturaVta = (e, p, u) => { llamadasSP.Add(p); throw new System.InvalidOperationException("SP falso"); }
            };

            _ = await Assert.ThrowsExceptionAsync<FacturacionException>(() => servicio.CrearFactura("1", 931870, "test"));

            CollectionAssert.AreEqual(new[] { 931870 }, llamadasSP);
        }

        [TestMethod]
        public async Task CrearFactura_AlCompletarConLineasSinAlbaranEnLaBD_BloqueaSinLlamarAlSP_Nesto658()
        {
            CabPedidoVta pedido = PedidoAlCompletar(931871);
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            ConfigurarFakeLineas(new List<LinPedidoVta>
            {
                new LinPedidoVta { Empresa = "1", Número = 931871, Estado = Constantes.EstadosLineaVenta.ALBARAN },
                new LinPedidoVta { Empresa = "1", Número = 931871, Estado = Constantes.EstadosLineaVenta.PENDIENTE }
            });
            var llamadasSP = new List<int>();
            var servicio = new ServicioFacturas(db)
            {
                ClienteExigeSuPedido = (e, c) => false,
                RecalculoPreventivoLineas = _ => Task.FromResult(false),
                ProcedimientoCrearFacturaVta = (e, p, u) => { llamadasSP.Add(p); return Task.FromResult("NV1"); },
                PermisoFacturarLoServido = u => false,
                PlazosSonDeLaFicha = p => false
            };

            var ex = await Assert.ThrowsExceptionAsync<FacturacionException>(() => servicio.CrearFactura("1", 931871, "test"));

            Assert.AreEqual(ReglaBloqueoModoFacturacion.CODIGO, ex.Context.ErrorCode);
            Assert.AreEqual(0, llamadasSP.Count);
        }

        /// <summary>SqlException no tiene constructor público: por reflexión, con el mensaje que da el RAISERROR (clase 11, estado 1).</summary>
        private static System.Data.SqlClient.SqlException SqlExceptionFalsa(string mensaje)
        {
            System.Reflection.ConstructorInfo ctorError = typeof(System.Data.SqlClient.SqlError)
                .GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .OrderBy(c => c.GetParameters().Length)
                .First(c => c.GetParameters().Length >= 7 && c.GetParameters()[0].ParameterType == typeof(int));
            object[] argumentos = ctorError.GetParameters().Select((p, i) =>
            {
                if (i == 0) return (object)50000;
                if (p.ParameterType == typeof(string)) return p.Name == "errorMessage" ? mensaje : "test";
                if (p.ParameterType == typeof(byte)) return p.Name == "errorClass" ? (byte)11 : (byte)1;
                if (p.ParameterType == typeof(int)) return 0;
                if (p.ParameterType == typeof(uint)) return 0u;
                return null;
            }).ToArray();
            var error = (System.Data.SqlClient.SqlError)ctorError.Invoke(argumentos);
            var errores = (System.Data.SqlClient.SqlErrorCollection)System.Activator.CreateInstance(
                typeof(System.Data.SqlClient.SqlErrorCollection), nonPublic: true);
            _ = typeof(System.Data.SqlClient.SqlErrorCollection)
                .GetMethod("Add", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .Invoke(errores, new object[] { error });
            return (System.Data.SqlClient.SqlException)typeof(System.Data.SqlClient.SqlException)
                .GetMethod("CreateException", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static, null,
                    new[] { typeof(System.Data.SqlClient.SqlErrorCollection), typeof(string) }, null)
                .Invoke(null, new object[] { errores, "11.0.0" });
        }
    }
}
