using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>
    /// Issue #214: GetDireccionesEntrega devolvía 500 (NullReferenceException) cuando el cliente
    /// no tenía contacto principal, porque la proyección desreferenciaba clienteDireccionPorDefecto null.
    /// </summary>
    [TestClass]
    public class PlantillaVentasControllerTests
    {
        [TestMethod]
        public void GetDireccionesEntrega_ClienteSinContactoPrincipal_NoLanza500YNingunaEsPorDefecto()
        {
            // Cliente con una sola dirección y SIN ninguna fila ClientePrincipal (el caso que petaba)
            var cliente = CrearClienteCompleto("1", "12345", "0", clientePrincipal: false);
            var controller = CrearControllerConClientes(cliente);

            // Antes del fix esto lanzaba NullReferenceException (500)
            var resultado = controller.GetDireccionesEntrega("1", "12345", 0).ToList();

            Assert.AreEqual(1, resultado.Count);
            Assert.IsFalse(resultado[0].esDireccionPorDefecto, "Sin contacto principal, ninguna dirección debe quedar marcada como por defecto");
        }

        [TestMethod]
        public void GetDireccionesEntrega_ClienteConContactoPrincipal_MarcaSoloLaDireccionPorDefecto()
        {
            var principal = CrearClienteCompleto("1", "12345", "0", clientePrincipal: true);
            principal.ContactoDefecto = "0";
            var otraDireccion = CrearClienteCompleto("1", "12345", "1", clientePrincipal: false);
            var controller = CrearControllerConClientes(principal, otraDireccion);

            var resultado = controller.GetDireccionesEntrega("1", "12345", 0).ToList();

            Assert.AreEqual(2, resultado.Count);
            Assert.IsTrue(resultado.Single(d => d.contacto == "0").esDireccionPorDefecto);
            Assert.IsFalse(resultado.Single(d => d.contacto == "1").esDireccionPorDefecto);
        }

        #region PonerStock (#257: de N+1 consultas a 2 agrupadas)

        // Los valores devueltos deben coincidir EXACTAMENTE con los del bucle antiguo
        // (ProductoPlantillaDTO.Stock/CantidadDisponible producto a producto).

        [TestMethod]
        public void PonerStock_VariosProductosYAlmacenes_CalculaStockDisponibleYLegacy()
        {
            var controller = CrearControllerConStocks(
                extractos: new[]
                {
                    Extracto("38697", "ALG", 10), Extracto("38697", "ALG", 5),   // se suman: 15
                    Extracto("38697", "REI", 3),
                    Extracto("12345", "ALG", 7)
                },
                reservas: new[]
                {
                    Reserva("38697", "ALG", 4, Constantes.EstadosLineaVenta.EN_CURSO),
                    Reserva("38697", "ALG", 2, Constantes.EstadosLineaVenta.PENDIENTE), // reservado ALG: 6
                    Reserva("38697", "REI", 1, Constantes.EstadosLineaVenta.EN_CURSO)
                });
            var param = new PlantillaVentasController.PonerStockParam
            {
                Almacenes = new List<string> { "ALG", "REI" },
                Lineas = new List<LineaPlantillaVenta>
                {
                    new LineaPlantillaVenta { producto = "38697" },
                    new LineaPlantillaVenta { producto = "12345" }
                }
            };

            List<LineaPlantillaVenta> resultado = controller.PonerStock(param);

            LineaPlantillaVenta linea = resultado.Single(l => l.producto == "38697");
            Assert.AreEqual(15, linea.stocks.Single(s => s.almacen == "ALG").stock);
            Assert.AreEqual(9, linea.stocks.Single(s => s.almacen == "ALG").cantidadDisponible); // 15 - 6
            Assert.AreEqual(2, linea.stocks.Single(s => s.almacen == "REI").cantidadDisponible); // 3 - 1
            Assert.AreEqual(9, linea.cantidadDisponible, "El campo legacy sale del primer almacén");
            Assert.AreEqual(11, linea.StockDisponibleTodosLosAlmacenes, "Suma de disponibles: 9 + 2");

            LineaPlantillaVenta sinReservas = resultado.Single(l => l.producto == "12345");
            Assert.AreEqual(7, sinReservas.stocks.Single(s => s.almacen == "ALG").cantidadDisponible);
            Assert.AreEqual(0, sinReservas.stocks.Single(s => s.almacen == "REI").stock);
        }

        [TestMethod]
        public void PonerStock_ProductoSinMovimientos_TodoACero()
        {
            var controller = CrearControllerConStocks(new ExtractoProducto[0], new LinPedidoVta[0]);
            var param = new PlantillaVentasController.PonerStockParam
            {
                Almacen = "ALG",
                Lineas = new List<LineaPlantillaVenta> { new LineaPlantillaVenta { producto = "99999" } }
            };

            List<LineaPlantillaVenta> resultado = controller.PonerStock(param);

            Assert.AreEqual(0, resultado[0].stocks.Single().stock);
            Assert.AreEqual(0, resultado[0].cantidadDisponible);
            Assert.AreEqual(0, resultado[0].StockDisponibleTodosLosAlmacenes);
        }

        [TestMethod]
        public void PonerStock_ConParametroDeUsuario_LosAlmacenesDelParametroMandanSobreLosDelCliente()
        {
            // #256: el usuario eligió ver solo ALG; aunque el cliente (viejo) mande los tres
            // almacenes hardcodeados, la API devuelve solo el elegido.
            var lector = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => lector.LeerParametro("1", @"NUEVAVISION\Carlos", "AlmacenesPlantillaVenta"))
                .Returns(" alg ");
            var controller = CrearControllerConStocks(
                new[] { Extracto("38697", "ALG", 10), Extracto("38697", "REI", 5) },
                new LinPedidoVta[0],
                lector);
            controller.User = new System.Security.Principal.GenericPrincipal(
                new System.Security.Principal.GenericIdentity(@"NUEVAVISION\Carlos"), null);
            var param = new PlantillaVentasController.PonerStockParam
            {
                Almacenes = new List<string> { "ALG", "ALC", "REI" },
                Lineas = new List<LineaPlantillaVenta> { new LineaPlantillaVenta { producto = "38697" } }
            };

            List<LineaPlantillaVenta> resultado = controller.PonerStock(param);

            Assert.AreEqual(1, resultado[0].stocks.Count, "Solo el almacén del parámetro (parseado con trim y mayúsculas)");
            Assert.AreEqual("ALG", resultado[0].stocks.Single().almacen);
            Assert.AreEqual(10, resultado[0].stocks.Single().stock);
        }

        [TestMethod]
        public void PonerStock_SinParametroDeUsuario_UsaLosAlmacenesDelCliente()
        {
            var lector = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => lector.LeerParametro(A<string>._, A<string>._, A<string>._)).Returns(null);
            var controller = CrearControllerConStocks(
                new[] { Extracto("38697", "ALG", 10), Extracto("38697", "REI", 5) },
                new LinPedidoVta[0],
                lector);
            controller.User = new System.Security.Principal.GenericPrincipal(
                new System.Security.Principal.GenericIdentity(@"NUEVAVISION\Carlos"), null);
            var param = new PlantillaVentasController.PonerStockParam
            {
                Almacenes = new List<string> { "ALG", "REI" },
                Lineas = new List<LineaPlantillaVenta> { new LineaPlantillaVenta { producto = "38697" } }
            };

            List<LineaPlantillaVenta> resultado = controller.PonerStock(param);

            Assert.AreEqual(2, resultado[0].stocks.Count, "Sin parámetro se respeta lo que mande el cliente");
        }

        [TestMethod]
        public void PonerStock_SiElLectorDeParametrosFalla_NoTumbaLaCarga()
        {
            var lector = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => lector.LeerParametro(A<string>._, A<string>._, A<string>._))
                .Throws(new System.Exception("BD caída"));
            var controller = CrearControllerConStocks(
                new[] { Extracto("38697", "ALG", 10) },
                new LinPedidoVta[0],
                lector);
            controller.User = new System.Security.Principal.GenericPrincipal(
                new System.Security.Principal.GenericIdentity(@"NUEVAVISION\Carlos"), null);
            var param = new PlantillaVentasController.PonerStockParam
            {
                Almacen = "ALG",
                Lineas = new List<LineaPlantillaVenta> { new LineaPlantillaVenta { producto = "38697" } }
            };

            List<LineaPlantillaVenta> resultado = controller.PonerStock(param);

            Assert.AreEqual(10, resultado[0].stocks.Single().stock);
        }

        [TestMethod]
        public void PonerStock_SumaLaEmpresaEspejoYExcluyeOtrasEmpresasYEstados()
        {
            var extractoOtraEmpresa = Extracto("38697", "ALG", 100);
            extractoOtraEmpresa.Empresa = "5";
            var reservaFacturada = Reserva("38697", "ALG", 50, Constantes.EstadosLineaVenta.FACTURA);
            var controller = CrearControllerConStocks(
                extractos: new[]
                {
                    Extracto("38697", "ALG", 10),
                    ExtractoEnEmpresa("38697", "ALG", 5, Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO),
                    extractoOtraEmpresa
                },
                reservas: new[]
                {
                    Reserva("38697", "ALG", 4, Constantes.EstadosLineaVenta.EN_CURSO),
                    reservaFacturada
                });
            var param = new PlantillaVentasController.PonerStockParam
            {
                Almacen = "ALG",
                Lineas = new List<LineaPlantillaVenta> { new LineaPlantillaVenta { producto = "38697" } }
            };

            List<LineaPlantillaVenta> resultado = controller.PonerStock(param);

            Assert.AreEqual(15, resultado[0].stocks.Single().stock, "Empresa 1 + espejo 3; la 5 no cuenta");
            Assert.AreEqual(11, resultado[0].stocks.Single().cantidadDisponible, "Las líneas facturadas no reservan");
        }

        private static PlantillaVentasController CrearControllerConStocks(ExtractoProducto[] extractos, LinPedidoVta[] reservas, ILectorParametrosUsuario lector = null)
        {
            var db = A.Fake<NVEntities>();
            var fakeExtractos = A.Fake<DbSet<ExtractoProducto>>(o => o.Implements<IQueryable<ExtractoProducto>>().Implements<IDbAsyncEnumerable<ExtractoProducto>>());
            ConfigurarFakeDbSet(fakeExtractos, extractos.AsQueryable());
            A.CallTo(() => db.ExtractosProducto).Returns(fakeExtractos);
            var fakeLineas = A.Fake<DbSet<LinPedidoVta>>(o => o.Implements<IQueryable<LinPedidoVta>>().Implements<IDbAsyncEnumerable<LinPedidoVta>>());
            ConfigurarFakeDbSet(fakeLineas, reservas.AsQueryable());
            A.CallTo(() => db.LinPedidoVtas).Returns(fakeLineas);

            return new PlantillaVentasController(A.Fake<IServicioPlantillaVenta>(), db, lector);
        }

        private static ExtractoProducto Extracto(string producto, string almacen, short cantidad)
            => ExtractoEnEmpresa(producto, almacen, cantidad, Constantes.Empresas.EMPRESA_POR_DEFECTO);

        private static ExtractoProducto ExtractoEnEmpresa(string producto, string almacen, short cantidad, string empresa)
            => new ExtractoProducto { Empresa = empresa, Número = producto, Almacén = almacen, Cantidad = cantidad };

        private static LinPedidoVta Reserva(string producto, string almacen, short cantidad, int estado)
            => new LinPedidoVta
            {
                Empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO,
                Producto = producto,
                Almacén = almacen,
                Cantidad = cantidad,
                Estado = (short)estado
            };

        #endregion

        #region PedidosPendientesDetalle (Nesto#550 / Nesto#554)

        [TestMethod]
        public void GetPedidosPendientesDetalle_AgrupaPorPedidoConFechaLineasBaseEntregaNotaYPicking()
        {
            var controller = CrearControllerConPedidos(
                cabeceras: new[]
                {
                    Cabecera(928141, new DateTime(2026, 10, 8), notaEntrega: false),
                    Cabecera(928422, new DateTime(2026, 10, 14), notaEntrega: true),
                    Cabecera(900000, new DateTime(2026, 1, 1), notaEntrega: false) // sin líneas pendientes: no sale
                },
                lineas: new[]
                {
                    LineaPendiente(928141, 100M, new DateTime(2026, 10, 20), estado: Constantes.EstadosLineaVenta.PENDIENTE, picking: null),
                    LineaPendiente(928141, 38.10M, new DateTime(2026, 10, 9), estado: Constantes.EstadosLineaVenta.EN_CURSO, picking: 55),
                    LineaPendiente(928141, 999M, new DateTime(2026, 10, 1), estado: Constantes.EstadosLineaVenta.ALBARAN, picking: 55), // albaranada: no cuenta
                    LineaPendiente(928422, 45.30M, new DateTime(2026, 10, 15), estado: Constantes.EstadosLineaVenta.EN_CURSO, picking: null),
                    LineaPendiente(900000, 10M, new DateTime(2026, 1, 2), estado: Constantes.EstadosLineaVenta.FACTURA, picking: null),
                    LineaPendiente(777777, 10M, new DateTime(2026, 10, 2), estado: Constantes.EstadosLineaVenta.PENDIENTE, picking: null, cliente: "99999") // otro cliente
                });

            List<PedidoPendientePlantillaDTO> resultado = controller.GetPedidosPendientesDetalle("1", "40535");

            Assert.AreEqual(2, resultado.Count);
            PedidoPendientePlantillaDTO normal = resultado[0];
            Assert.AreEqual(928141, normal.Numero, "Mismo orden que GetPedidosPendientes: por número");
            Assert.AreEqual(new DateTime(2026, 10, 8), normal.Fecha);
            Assert.AreEqual(2, normal.NumeroLineas, "Solo las líneas pendientes (estado -1..1)");
            Assert.AreEqual(138.10M, normal.BaseImponible);
            Assert.AreEqual(new DateTime(2026, 10, 9), normal.FechaEntrega, "La entrega más próxima de las pendientes");
            Assert.IsFalse(normal.NotaEntrega);
            Assert.IsTrue(normal.TienePicking);
            Assert.IsFalse(normal.Retenido);

            PedidoPendientePlantillaDTO nota = resultado[1];
            Assert.AreEqual(928422, nota.Numero);
            Assert.IsTrue(nota.NotaEntrega, "Nesto#554: la plantilla no ofrece modificar las notas de entrega");
            Assert.AreEqual(1, nota.NumeroLineas);
            Assert.AreEqual(45.30M, nota.BaseImponible);
            Assert.IsFalse(nota.TienePicking);
        }

        [TestMethod]
        public void GetPedidosPendientesDetalle_EntregaMasAllaDelAvisoDeFechaLejana_EsRetenido()
        {
            DateTime hoy = DateTime.Today;
            var controller = CrearControllerConPedidos(
                cabeceras: new[] { Cabecera(929057, hoy, notaEntrega: false), Cabecera(929058, hoy, notaEntrega: false) },
                lineas: new[]
                {
                    LineaPendiente(929057, 10M, hoy.AddYears(1), estado: Constantes.EstadosLineaVenta.PENDIENTE, picking: null),
                    LineaPendiente(929058, 10M, hoy.AddDays(Constantes.Pedidos.DIAS_AVISO_FECHA_ENTREGA_LEJANA), estado: Constantes.EstadosLineaVenta.PENDIENTE, picking: null)
                });

            List<PedidoPendientePlantillaDTO> resultado = controller.GetPedidosPendientesDetalle("1", "40535");

            Assert.IsTrue(resultado.Single(p => p.Numero == 929057).Retenido, "Al año que viene: la costumbre de NestoAPI#698");
            Assert.IsFalse(resultado.Single(p => p.Numero == 929058).Retenido, "Justo en el límite no es retenido");
        }

        [TestMethod]
        public void GetPedidosPendientesDetalle_SinPendientes_ListaVacia()
        {
            var controller = CrearControllerConPedidos(new CabPedidoVta[0], new LinPedidoVta[0]);

            Assert.AreEqual(0, controller.GetPedidosPendientesDetalle("1", "40535").Count);
        }

        private static PlantillaVentasController CrearControllerConPedidos(CabPedidoVta[] cabeceras, LinPedidoVta[] lineas)
        {
            var db = A.Fake<NVEntities>();
            var fakeCabeceras = A.Fake<DbSet<CabPedidoVta>>(o => o.Implements<IQueryable<CabPedidoVta>>().Implements<IDbAsyncEnumerable<CabPedidoVta>>());
            ConfigurarFakeDbSet(fakeCabeceras, cabeceras.AsQueryable());
            A.CallTo(() => db.CabPedidoVtas).Returns(fakeCabeceras);
            var fakeLineas = A.Fake<DbSet<LinPedidoVta>>(o => o.Implements<IQueryable<LinPedidoVta>>().Implements<IDbAsyncEnumerable<LinPedidoVta>>());
            ConfigurarFakeDbSet(fakeLineas, lineas.AsQueryable());
            A.CallTo(() => db.LinPedidoVtas).Returns(fakeLineas);

            return new PlantillaVentasController(A.Fake<IServicioPlantillaVenta>(), db);
        }

        private static CabPedidoVta Cabecera(int numero, DateTime fecha, bool notaEntrega)
            => new CabPedidoVta { Empresa = "1", Número = numero, Nº_Cliente = "40535", Fecha = fecha, NotaEntrega = notaEntrega };

        private static LinPedidoVta LineaPendiente(int numero, decimal baseImponible, DateTime fechaEntrega, int estado, int? picking, string cliente = "40535")
            => new LinPedidoVta
            {
                Empresa = "1",
                Número = numero,
                Nº_Cliente = cliente,
                Base_Imponible = baseImponible,
                Fecha_Entrega = fechaEntrega,
                Estado = (short)estado,
                Picking = picking
            };

        #endregion

        #region Helpers

        private static PlantillaVentasController CrearControllerConClientes(params Cliente[] clientes)
        {
            var db = A.Fake<NVEntities>();
            var fakeClientes = A.Fake<DbSet<Cliente>>(o => o.Implements<IQueryable<Cliente>>().Implements<IDbAsyncEnumerable<Cliente>>());
            ConfigurarFakeDbSet(fakeClientes, clientes.AsQueryable());
            A.CallTo(() => db.Clientes).Returns(fakeClientes);

            return new PlantillaVentasController(A.Fake<IServicioPlantillaVenta>(), db);
        }

        private static Cliente CrearClienteCompleto(string empresa, string numero, string contacto, bool clientePrincipal)
        {
            return new Cliente
            {
                Empresa = empresa,
                Nº_Cliente = numero,
                Contacto = contacto,
                Estado = 0,
                ClientePrincipal = clientePrincipal,
                ContactoDefecto = contacto,
                CodPostal = "28000",
                ComentarioPicking = "",
                ComentarioRuta = "",
                Comentarios = "",
                Dirección = "Calle Test 1",
                IVA = "G21",
                Nombre = "CLIENTE TEST",
                Población = "MADRID",
                Provincia = "MADRID",
                Vendedor = "NV",
                PeriodoFacturación = "NOR",
                CCC = "",
                Ruta = "",
                CIF_NIF = null,
                CondPagoClientes = new List<CondPagoCliente>
                {
                    new CondPagoCliente { ImporteMínimo = 0, FormaPago = "CONT", PlazosPago = "CONTADO" }
                },
                PersonasContactoClientes = new List<PersonaContactoCliente>()
            };
        }

        private static void ConfigurarFakeDbSet<T>(DbSet<T> fakeDbSet, IQueryable<T> data) where T : class
        {
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeDbSet).GetAsyncEnumerator())
                .Returns(new TestDbAsyncEnumerator<T>(data.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Provider)
                .Returns(new TestDbAsyncQueryProvider<T>(data.Provider));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).GetEnumerator()).Returns(data.GetEnumerator());
        }

        #endregion
    }

    /// <summary>
    /// Sugerencia 1660 (abonos en tienda): GET api/PlantillaVentas/UltimasVentasProductoCliente ampliado de forma ADITIVA
    /// (pedido, albarán, factura, precio y cada descuento; soloVentas y maximo opcionales).
    /// </summary>
    [TestClass]
    public class UltimasVentasProductoClienteTests
    {
        private static LinPedidoVta Linea(int pedido, DateTime? fechaAlbaran, short cantidad, string empresa = "1", string cliente = "15191",
            string producto = "17404", int? albaran = 700, string factura = "NV26/1234  ")
        {
            return new LinPedidoVta
            {
                Empresa = empresa, Número = pedido, Nº_Cliente = cliente, Producto = producto, Fecha_Albarán = fechaAlbaran,
                Cantidad = cantidad, Precio = 10m, Bruto = 10m * cantidad, DescuentoCliente = 0.1m, DescuentoProducto = 0.05m,
                Descuento = 0.02m, DescuentoPP = 0.03m, SumaDescuentos = 0.2m, Base_Imponible = 8m * cantidad, Aplicar_Dto = true,
                Nº_Albarán = albaran, Nº_Factura = factura
            };
        }

        private static List<UltimasVentasProductoClienteDTO> Consultar(IEnumerable<LinPedidoVta> lineas, bool soloVentas = false,
            int maximo = PlantillaVentasController.ULTIMAS_VENTAS_POR_DEFECTO)
            => PlantillaVentasController.ConsultaUltimasVentas(lineas.AsQueryable(), "1", "3", "15191", "17404", soloVentas, maximo).ToList();

        [TestMethod]
        public void UltimasVentas_LosCamposDeSiempreNoCambianYLlevanLosNuevos()
        {
            var r = Consultar(new[] { Linea(931000, new DateTime(2026, 12, 1), 2) }).Single();

            Assert.AreEqual(new DateTime(2026, 12, 1), r.fecha);
            Assert.AreEqual((short)2, r.cantidad);
            Assert.AreEqual(10m, r.precioBruto);
            Assert.AreEqual(0.2m, r.descuentos);
            Assert.AreEqual(8m, r.precioNeto);
            Assert.AreEqual(931000, r.pedido);
            Assert.AreEqual(700, r.albaran);
            Assert.AreEqual("NV26/1234  ", r.factura, "La consulta no recorta; lo hace la acción");
            Assert.AreEqual(10m, r.precio);
            Assert.AreEqual(0.1m, r.descuentoCliente);
            Assert.AreEqual(0.05m, r.descuentoProducto);
            Assert.AreEqual(0.02m, r.descuentoLinea);
            Assert.AreEqual(0.03m, r.descuentoPP);
            Assert.IsTrue(r.aplicarDescuento);
        }

        [TestMethod]
        public void UltimasVentas_PorDefectoIncluyeAbonosYSoloVentasLosQuita()
        {
            var lineas = new[]
            {
                Linea(1, new DateTime(2026, 12, 3), -1, factura: "RV26/5"),
                Linea(2, new DateTime(2026, 12, 2), 1),
                Linea(3, new DateTime(2026, 12, 1), 0)
            };

            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, Consultar(lineas).Select(v => v.pedido).ToArray(), "Como hoy: con abonos");
            CollectionAssert.AreEqual(new[] { 2 }, Consultar(lineas, soloVentas: true).Select(v => v.pedido).ToArray(), "Solo Cantidad > 0");
        }

        [TestMethod]
        public void UltimasVentas_MaximoPorDefecto10_ConTopeY_CeroONegativoEsElDeSiempre()
        {
            List<LinPedidoVta> lineas = Enumerable.Range(1, 150).Select(i => Linea(i, new DateTime(2026, 1, 1).AddDays(i), 1)).ToList();

            Assert.AreEqual(10, Consultar(lineas).Count);
            Assert.AreEqual(150, Consultar(lineas).First().pedido, "La más reciente primero");
            Assert.AreEqual(25, Consultar(lineas, maximo: 25).Count);
            Assert.AreEqual(PlantillaVentasController.ULTIMAS_VENTAS_TOPE, Consultar(lineas, maximo: 100000).Count);
            Assert.AreEqual(10, Consultar(lineas, maximo: 0).Count);
            Assert.AreEqual(10, Consultar(lineas, maximo: -5).Count);
        }

        [TestMethod]
        public void UltimasVentas_FiltraEmpresaYSuIvaClienteProductoYConAlbaran()
        {
            var lineas = new[]
            {
                Linea(1, new DateTime(2026, 12, 1), 1),
                Linea(2, new DateTime(2026, 12, 2), 1, empresa: "3"),
                Linea(3, new DateTime(2026, 12, 3), 1, empresa: "2"),
                Linea(4, new DateTime(2026, 12, 4), 1, cliente: "1"),
                Linea(5, new DateTime(2026, 12, 5), 1, producto: "1"),
                Linea(6, null, 1, albaran: null, factura: null)
            };

            CollectionAssert.AreEquivalent(new[] { 1, 2 }, Consultar(lineas).Select(v => v.pedido).ToArray());
        }

        [TestMethod]
        public void UltimasVentas_JsonConLosNombresDeSiempreYLosNuevos()
        {
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(Consultar(new[] { Linea(931000, new DateTime(2026, 12, 1), 2, albaran: null) }).Single());

            foreach (string campo in new[] { "fecha", "cantidad", "precioBruto", "descuentos", "precioNeto", "pedido", "albaran", "factura", "precio",
                "descuentoCliente", "descuentoProducto", "descuentoLinea", "descuentoPP", "aplicarDescuento" })
            {
                StringAssert.Contains(json, "\"" + campo + "\":");
            }
            StringAssert.Contains(json, "\"albaran\":null");
        }

        [TestMethod]
        public void UltimasVentas_ParametrosNuevosOpcionalesYMismoFiltroDeClientesDeTienda()
        {
            System.Reflection.MethodInfo metodo = typeof(PlantillaVentasController).GetMethod(nameof(PlantillaVentasController.GetUltimasVentasProductoCliente));
            System.Reflection.ParameterInfo[] parametros = metodo.GetParameters();

            CollectionAssert.AreEqual(new[] { "empresa", "clienteUltimasVentas", "productoUltimasVentas", "soloVentas", "maximo" },
                parametros.Select(p => p.Name).ToArray());
            Assert.IsTrue(parametros[3].IsOptional && false.Equals(parametros[3].DefaultValue));
            Assert.IsTrue(parametros[4].IsOptional && 10.Equals(parametros[4].DefaultValue));
            Assert.IsTrue(metodo.GetCustomAttributes(typeof(NestoAPI.Infraestructure.Seguridad.CerradoAClientesTiendaAttribute), true).Any());
        }
    }
}
