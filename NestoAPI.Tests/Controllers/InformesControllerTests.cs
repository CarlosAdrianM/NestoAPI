using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Informes;
using NestoAPI.Models.Informes;

namespace NestoAPI.Tests.Controllers
{
    [TestClass]
    public class InformesControllerTests
    {
        private IInformesService _servicio;
        private InformesController _controller;

        [TestInitialize]
        public void Setup()
        {
            _servicio = A.Fake<IInformesService>();
            _controller = new InformesController(_servicio);
            _controller.User = new GenericPrincipal(new GenericIdentity("testuser"), null);
        }

        [TestMethod]
        public async Task GetResumenVentas_PasaLosParametrosCorrectosAlServicio()
        {
            DateTime desde = new DateTime(2026, 1, 1);
            DateTime hasta = new DateTime(2026, 3, 31);
            bool soloFacturas = true;

            A.CallTo(() => _servicio.LeerResumenVentasAsync(desde, hasta, soloFacturas))
                .Returns(new List<ResumenVentasDTO>());

            await _controller.GetResumenVentas(desde, hasta, soloFacturas);

            A.CallTo(() => _servicio.LeerResumenVentasAsync(desde, hasta, soloFacturas))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetResumenVentas_DevuelveOkConLaListaDelServicio()
        {
            var lista = new List<ResumenVentasDTO>
            {
                new ResumenVentasDTO
                {
                    Grupo = "NV",
                    Vendedor = "AM",
                    NombreVendedor = "Ana Martínez",
                    VtaNV = 1500m,
                    VtaCV = 200m,
                    VtaVC = 50m,
                    VtaUL = 0m,
                    VtaTotal = 1750m
                },
                new ResumenVentasDTO
                {
                    Grupo = "CV",
                    Vendedor = "JG",
                    NombreVendedor = "Juan García",
                    VtaNV = 0m,
                    VtaCV = 800m,
                    VtaVC = 100m,
                    VtaUL = 50m,
                    VtaTotal = 950m
                }
            };

            A.CallTo(() => _servicio.LeerResumenVentasAsync(A<DateTime>.Ignored, A<DateTime>.Ignored, A<bool>.Ignored))
                .Returns(lista);

            var resultado = await _controller.GetResumenVentas(new DateTime(2026, 1, 1), new DateTime(2026, 3, 31), false);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<ResumenVentasDTO>>));
            var okResult = (OkNegotiatedContentResult<List<ResumenVentasDTO>>)resultado;
            Assert.AreEqual(2, okResult.Content.Count);
            Assert.AreEqual("Ana Martínez", okResult.Content[0].NombreVendedor);
            Assert.AreEqual(1750m, okResult.Content[0].VtaTotal);
            Assert.AreEqual("Juan García", okResult.Content[1].NombreVendedor);
        }

        [TestMethod]
        public async Task GetResumenVentas_CuandoServicioDevuelveListaVacia_DevuelveOkVacia()
        {
            A.CallTo(() => _servicio.LeerResumenVentasAsync(A<DateTime>.Ignored, A<DateTime>.Ignored, A<bool>.Ignored))
                .Returns(new List<ResumenVentasDTO>());

            var resultado = await _controller.GetResumenVentas(new DateTime(2026, 1, 1), new DateTime(2026, 1, 31), true);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<ResumenVentasDTO>>));
            var okResult = (OkNegotiatedContentResult<List<ResumenVentasDTO>>)resultado;
            Assert.AreEqual(0, okResult.Content.Count);
        }

        [TestMethod]
        [ExpectedException(typeof(InvalidOperationException))]
        public async Task GetResumenVentas_CuandoServicioLanzaExcepcion_LaPropaga()
        {
            A.CallTo(() => _servicio.LeerResumenVentasAsync(A<DateTime>.Ignored, A<DateTime>.Ignored, A<bool>.Ignored))
                .Throws(new InvalidOperationException("Error en el SP"));

            await _controller.GetResumenVentas(new DateTime(2026, 1, 1), new DateTime(2026, 3, 31), false);
        }

        [TestMethod]
        public void InformesController_TieneAuthorizeAttribute()
        {
            var authorizeAttributes = typeof(InformesController)
                .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true);

            Assert.IsTrue(authorizeAttributes.Length > 0,
                "InformesController debe tener [Authorize] a nivel de clase");
        }

        // ----- ResumenVentas PDF (migración RDLC -> QuestPDF, vista comparativa) -----

        [TestMethod]
        public async Task GetResumenVentasPdf_DevuelvePdfConContentTypeCorrecto()
        {
            A.CallTo(() => _servicio.LeerResumenVentasAsync(A<DateTime>.Ignored, A<DateTime>.Ignored, A<bool>.Ignored))
                .Returns(new List<ResumenVentasDTO>
                {
                    new ResumenVentasDTO { Grupo = "NV", Vendedor = "AM", NombreVendedor = "Ana", VtaNV = 1500m, VtaCV = 1200m, VtaTotal = 2700m }
                });

            var respuesta = await _controller.GetResumenVentasPdf(new DateTime(2026, 1, 1), new DateTime(2026, 3, 31), true);

            Assert.AreEqual(System.Net.HttpStatusCode.OK, respuesta.StatusCode);
            Assert.AreEqual("application/pdf", respuesta.Content.Headers.ContentType.MediaType);
            byte[] bytes = await respuesta.Content.ReadAsByteArrayAsync();
            Assert.IsTrue(bytes.Length > 0, "El PDF debe tener contenido");
            Assert.AreEqual(0x25, bytes[0]); // firma %PDF
        }

        [TestMethod]
        public async Task GetResumenVentasPdf_PasaLosParametrosAlServicio()
        {
            DateTime desde = new DateTime(2026, 1, 1);
            DateTime hasta = new DateTime(2026, 3, 31);
            A.CallTo(() => _servicio.LeerResumenVentasAsync(desde, hasta, true))
                .Returns(new List<ResumenVentasDTO>());

            await _controller.GetResumenVentasPdf(desde, hasta, true);

            A.CallTo(() => _servicio.LeerResumenVentasAsync(desde, hasta, true))
                .MustHaveHappenedOnceExactly();
        }

        // ----- ControlPedidos (1A.2) -----

        [TestMethod]
        public async Task GetControlPedidos_LlamaAlServicio()
        {
            A.CallTo(() => _servicio.LeerControlPedidosAsync())
                .Returns(new List<ControlPedidosDTO>());

            await _controller.GetControlPedidos();

            A.CallTo(() => _servicio.LeerControlPedidosAsync())
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetControlPedidos_DevuelveOkConLaListaDelServicio()
        {
            var lista = new List<ControlPedidosDTO>
            {
                new ControlPedidosDTO
                {
                    Pedido = 12345,
                    Producto = "38697",
                    Ruta = "MAD",
                    Cliente = "15191",
                    Vendedor = "AM",
                    Nombre = "Crema Hidratante",
                    Familia = "Eva Visnú",
                    CantidadPedido = 2,
                    CantidadTotal = 5
                },
                new ControlPedidosDTO
                {
                    Pedido = 12346,
                    Producto = "12345",
                    Ruta = "BCN",
                    Cliente = "20001",
                    Vendedor = "JG",
                    Nombre = "Champú",
                    Familia = "Lisap",
                    CantidadPedido = 1,
                    CantidadTotal = 1
                }
            };

            A.CallTo(() => _servicio.LeerControlPedidosAsync())
                .Returns(lista);

            var resultado = await _controller.GetControlPedidos();

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<ControlPedidosDTO>>));
            var okResult = (OkNegotiatedContentResult<List<ControlPedidosDTO>>)resultado;
            Assert.AreEqual(2, okResult.Content.Count);
            Assert.AreEqual(12345, okResult.Content[0].Pedido);
            Assert.AreEqual("Crema Hidratante", okResult.Content[0].Nombre);
            Assert.AreEqual(5, okResult.Content[0].CantidadTotal);
            Assert.AreEqual("Champú", okResult.Content[1].Nombre);
        }

        [TestMethod]
        public async Task GetControlPedidos_CuandoServicioDevuelveListaVacia_DevuelveOkVacia()
        {
            A.CallTo(() => _servicio.LeerControlPedidosAsync())
                .Returns(new List<ControlPedidosDTO>());

            var resultado = await _controller.GetControlPedidos();

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<ControlPedidosDTO>>));
            var okResult = (OkNegotiatedContentResult<List<ControlPedidosDTO>>)resultado;
            Assert.AreEqual(0, okResult.Content.Count);
        }

        [TestMethod]
        [ExpectedException(typeof(InvalidOperationException))]
        public async Task GetControlPedidos_CuandoServicioLanzaExcepcion_LaPropaga()
        {
            A.CallTo(() => _servicio.LeerControlPedidosAsync())
                .Throws(new InvalidOperationException("Error en el SP"));

            await _controller.GetControlPedidos();
        }

        // ----- ControlPedidos PDF (migración RDLC -> QuestPDF) -----

        [TestMethod]
        public async Task GetControlPedidosPdf_DevuelvePdfConContentTypeCorrecto()
        {
            A.CallTo(() => _servicio.LeerControlPedidosAsync())
                .Returns(new List<ControlPedidosDTO>
                {
                    new ControlPedidosDTO
                    {
                        Pedido = 12345, Producto = "38697", Nombre = "Crema",
                        Familia = "Eva Visnú", CantidadPedido = 2, CantidadTotal = 5
                    }
                });

            var respuesta = await _controller.GetControlPedidosPdf();

            Assert.AreEqual(System.Net.HttpStatusCode.OK, respuesta.StatusCode);
            Assert.AreEqual("application/pdf", respuesta.Content.Headers.ContentType.MediaType);
            byte[] bytes = await respuesta.Content.ReadAsByteArrayAsync();
            Assert.IsTrue(bytes.Length > 0, "El PDF debe tener contenido");
            Assert.AreEqual(0x25, bytes[0]); // firma %PDF
        }

        [TestMethod]
        public async Task GetControlPedidosPdf_LlamaAlServicio()
        {
            A.CallTo(() => _servicio.LeerControlPedidosAsync())
                .Returns(new List<ControlPedidosDTO>());

            await _controller.GetControlPedidosPdf();

            A.CallTo(() => _servicio.LeerControlPedidosAsync())
                .MustHaveHappenedOnceExactly();
        }

        // ----- DetalleRapports (1A.3) -----

        [TestMethod]
        public async Task GetDetalleRapports_PasaLosParametrosCorrectosAlServicio()
        {
            DateTime desde = new DateTime(2026, 4, 1);
            DateTime hasta = new DateTime(2026, 4, 10);
            string listaVendedores = "AM,JG,MR";

            A.CallTo(() => _servicio.LeerDetalleRapportsAsync(desde, hasta, listaVendedores))
                .Returns(new List<DetalleRapportsDTO>());

            await _controller.GetDetalleRapports(desde, hasta, listaVendedores);

            A.CallTo(() => _servicio.LeerDetalleRapportsAsync(desde, hasta, listaVendedores))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetDetalleRapports_DevuelveOkConLaListaDelServicio()
        {
            var lista = new List<DetalleRapportsDTO>
            {
                new DetalleRapportsDTO
                {
                    Usuario = "AM",
                    Empresa = "1",
                    NombreEmpresa = "Nueva Visión",
                    Cliente = "15191",
                    Direccion = "Calle Mayor 1",
                    Comentarios = "Llamada para reposición",
                    HoraLlamada = new DateTime(2026, 4, 10, 10, 30, 0),
                    EstadoCliente = 0,
                    AcumuladoMes = 1500,
                    Tipo = "Llamada",
                    Pedido = true,
                    Vendedor = "AM",
                    CodigoPostal = "28001",
                    Poblacion = "Madrid",
                    EstadoRapport = 9
                },
                new DetalleRapportsDTO
                {
                    Usuario = "JG",
                    Vendedor = "JG",
                    Cliente = "20001",
                    Pedido = false,
                    EstadoRapport = 9
                }
            };

            A.CallTo(() => _servicio.LeerDetalleRapportsAsync(A<DateTime>.Ignored, A<DateTime>.Ignored, A<string>.Ignored))
                .Returns(lista);

            var resultado = await _controller.GetDetalleRapports(new DateTime(2026, 4, 1), new DateTime(2026, 4, 10), "AM,JG");

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<DetalleRapportsDTO>>));
            var okResult = (OkNegotiatedContentResult<List<DetalleRapportsDTO>>)resultado;
            Assert.AreEqual(2, okResult.Content.Count);
            Assert.AreEqual("Nueva Visión", okResult.Content[0].NombreEmpresa);
            Assert.AreEqual(1500, okResult.Content[0].AcumuladoMes);
            Assert.IsTrue(okResult.Content[0].Pedido.Value);
            Assert.AreEqual("JG", okResult.Content[1].Vendedor);
            Assert.IsFalse(okResult.Content[1].Pedido.Value);
        }

        [TestMethod]
        public async Task GetDetalleRapports_CuandoServicioDevuelveListaVacia_DevuelveOkVacia()
        {
            A.CallTo(() => _servicio.LeerDetalleRapportsAsync(A<DateTime>.Ignored, A<DateTime>.Ignored, A<string>.Ignored))
                .Returns(new List<DetalleRapportsDTO>());

            var resultado = await _controller.GetDetalleRapports(new DateTime(2026, 4, 1), new DateTime(2026, 4, 10), "");

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<DetalleRapportsDTO>>));
            var okResult = (OkNegotiatedContentResult<List<DetalleRapportsDTO>>)resultado;
            Assert.AreEqual(0, okResult.Content.Count);
        }

        [TestMethod]
        [ExpectedException(typeof(InvalidOperationException))]
        public async Task GetDetalleRapports_CuandoServicioLanzaExcepcion_LaPropaga()
        {
            A.CallTo(() => _servicio.LeerDetalleRapportsAsync(A<DateTime>.Ignored, A<DateTime>.Ignored, A<string>.Ignored))
                .Throws(new InvalidOperationException("Error en el SP"));

            await _controller.GetDetalleRapports(new DateTime(2026, 4, 1), new DateTime(2026, 4, 10), "AM");
        }

        // ----- ExtractoContable (1A.7) -----

        [TestMethod]
        public async Task GetExtractoContable_PasaLosParametrosCorrectosAlServicio()
        {
            DateTime desde = new DateTime(2026, 1, 1);
            DateTime hasta = new DateTime(2026, 3, 31);

            A.CallTo(() => _servicio.LeerExtractoContableAsync("1", "43000000", desde, hasta))
                .Returns(new List<ExtractoContableDTO>());

            await _controller.GetExtractoContable("1", "43000000", desde, hasta);

            A.CallTo(() => _servicio.LeerExtractoContableAsync("1", "43000000", desde, hasta))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetExtractoContable_DevuelveOkConLaListaDelServicio()
        {
            var lista = new List<ExtractoContableDTO>
            {
                new ExtractoContableDTO
                {
                    Id = 1, Empresa = "1", Fecha = new DateTime(2026, 1, 15),
                    Documento = "FRA/100", Concepto = "Compra material",
                    Debe = 100m, Haber = 0m, Saldo = 100m,
                    Delegacion = "ALG", FormaVenta = "VAR"
                }
            };
            A.CallTo(() => _servicio.LeerExtractoContableAsync(A<string>.Ignored, A<string>.Ignored, A<DateTime>.Ignored, A<DateTime>.Ignored))
                .Returns(lista);

            var resultado = await _controller.GetExtractoContable("1", "43000000", new DateTime(2026, 1, 1), new DateTime(2026, 3, 31));

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<ExtractoContableDTO>>));
            var ok = (OkNegotiatedContentResult<List<ExtractoContableDTO>>)resultado;
            Assert.AreEqual(1, ok.Content.Count);
            Assert.AreEqual(100m, ok.Content[0].Saldo);
        }

        [TestMethod]
        [ExpectedException(typeof(InvalidOperationException))]
        public async Task GetExtractoContable_CuandoServicioLanzaExcepcion_LaPropaga()
        {
            A.CallTo(() => _servicio.LeerExtractoContableAsync(A<string>.Ignored, A<string>.Ignored, A<DateTime>.Ignored, A<DateTime>.Ignored))
                .Throws(new InvalidOperationException("Error en la query"));

            await _controller.GetExtractoContable("1", "43000000", new DateTime(2026, 1, 1), new DateTime(2026, 3, 31));
        }

        // ----- UbicacionesInventario (1A.9) -----

        [TestMethod]
        public async Task GetUbicacionesInventario_PasaLaEmpresaAlServicio()
        {
            A.CallTo(() => _servicio.LeerUbicacionesInventarioAsync("1"))
                .Returns(new List<UbicacionesInventarioDTO>());

            await _controller.GetUbicacionesInventario("1");

            A.CallTo(() => _servicio.LeerUbicacionesInventarioAsync("1"))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetUbicacionesInventario_DevuelveOkConLaListaDelServicio()
        {
            var lista = new List<UbicacionesInventarioDTO>
            {
                new UbicacionesInventarioDTO
                {
                    Pasillo = "A", Fila = "01", Columna = "03",
                    Producto = "12345", CodigoBarras = "8400000000001",
                    Nombre = "Crema manos", Tamanno = 100, UnidadMedida = "ml",
                    Familia = "Eva Visnu"
                }
            };
            A.CallTo(() => _servicio.LeerUbicacionesInventarioAsync(A<string>.Ignored))
                .Returns(lista);

            var resultado = await _controller.GetUbicacionesInventario("1");

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<UbicacionesInventarioDTO>>));
            var ok = (OkNegotiatedContentResult<List<UbicacionesInventarioDTO>>)resultado;
            Assert.AreEqual(1, ok.Content.Count);
            Assert.AreEqual("12345", ok.Content[0].Producto);
        }

        // ----- KitsQueSePuedenMontar (1A.10) -----

        [TestMethod]
        public async Task GetKitsQueSePuedenMontar_PasaLosParametrosCorrectosAlServicio()
        {
            A.CallTo(() => _servicio.LeerKitsQueSePuedenMontarAsync("1", "20/04/26", "ALG", "(ruta='AT ')"))
                .Returns(new List<KitsQueSePuedenMontarDTO>());

            await _controller.GetKitsQueSePuedenMontar("1", "20/04/26", "ALG", "(ruta='AT ')");

            A.CallTo(() => _servicio.LeerKitsQueSePuedenMontarAsync("1", "20/04/26", "ALG", "(ruta='AT ')"))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetKitsQueSePuedenMontar_DevuelveOkConLaListaDelServicio()
        {
            var lista = new List<KitsQueSePuedenMontarDTO>
            {
                new KitsQueSePuedenMontarDTO
                {
                    Tipo = "NORMAL", Kit = "K-001", Nombre = "Pack promoción",
                    CantidadAMontar = 5, CodigoBarras = "8400000000002"
                }
            };
            A.CallTo(() => _servicio.LeerKitsQueSePuedenMontarAsync(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored))
                .Returns(lista);

            var resultado = await _controller.GetKitsQueSePuedenMontar("1", "20/04/26", "ALG", "(ruta='AT ')");

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<KitsQueSePuedenMontarDTO>>));
            var ok = (OkNegotiatedContentResult<List<KitsQueSePuedenMontarDTO>>)resultado;
            Assert.AreEqual(5, ok.Content[0].CantidadAMontar);
        }

        // ----- MontarKitProductos (1A.11) -----

        [TestMethod]
        public async Task GetMontarKitProductos_PasaElTraspasoAlServicio()
        {
            A.CallTo(() => _servicio.LeerMontarKitProductosAsync(12345))
                .Returns(new List<MontarKitProductosDTO>());

            await _controller.GetMontarKitProductos(12345);

            A.CallTo(() => _servicio.LeerMontarKitProductosAsync(12345))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetMontarKitProductos_DevuelveOkConLaListaDelServicio()
        {
            var lista = new List<MontarKitProductosDTO>
            {
                new MontarKitProductosDTO
                {
                    Producto = "12345", Nombre = "Componente", Tamanno = 50,
                    UnidadMedida = "ml", Familia = "Lisap", Cantidad = 2,
                    Pasillo = "A", Fila = "01", Columna = "03",
                    CodigoBarras = "8400000000003"
                }
            };
            A.CallTo(() => _servicio.LeerMontarKitProductosAsync(A<int>.Ignored))
                .Returns(lista);

            var resultado = await _controller.GetMontarKitProductos(12345);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<MontarKitProductosDTO>>));
            var ok = (OkNegotiatedContentResult<List<MontarKitProductosDTO>>)resultado;
            Assert.AreEqual(2, ok.Content[0].Cantidad);
        }

        // ----- Picking (1A.4) -----

        [TestMethod]
        public async Task GetPicking_PasaLosParametrosCorrectosAlServicio()
        {
            A.CallTo(() => _servicio.LeerPickingAsync(12345, "1", 1))
                .Returns(new List<PickingDTO>());

            await _controller.GetPicking(12345, "1", 1);

            A.CallTo(() => _servicio.LeerPickingAsync(12345, "1", 1))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetPicking_DevuelveOkConLaListaDelServicio()
        {
            var lista = new List<PickingDTO>
            {
                new PickingDTO
                {
                    Proveedor = "1001", Producto = "12345", CodigoBarras = "8400000000001",
                    Descripcion = "Crema", Tamanno = 500, UnidadMedida = "ml",
                    Subgrupo = "Cremas", Cantidad = 3, CantidadCajas = 1,
                    Pasillo = "A", Fila = "01", Columna = "02"
                }
            };
            A.CallTo(() => _servicio.LeerPickingAsync(A<int>.Ignored, A<string>.Ignored, A<int>.Ignored))
                .Returns(lista);

            var resultado = await _controller.GetPicking(12345, "1", 1);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<PickingDTO>>));
            var ok = (OkNegotiatedContentResult<List<PickingDTO>>)resultado;
            Assert.AreEqual("12345", ok.Content[0].Producto);
            Assert.AreEqual(3, ok.Content[0].Cantidad);
        }

        [TestMethod]
        public async Task GetPicking_ListaVacia_DevuelveOkVacia()
        {
            A.CallTo(() => _servicio.LeerPickingAsync(A<int>.Ignored, A<string>.Ignored, A<int>.Ignored))
                .Returns(new List<PickingDTO>());

            var resultado = await _controller.GetPicking(99999, "1", 1);

            var ok = (OkNegotiatedContentResult<List<PickingDTO>>)resultado;
            Assert.AreEqual(0, ok.Content.Count);
        }

        [TestMethod]
        public async Task GetUltimoPicking_DevuelveOkConElValorDelServicio()
        {
            A.CallTo(() => _servicio.LeerUltimoPickingAsync()).Returns(98765);

            var resultado = await _controller.GetUltimoPicking();

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<int>));
            var ok = (OkNegotiatedContentResult<int>)resultado;
            Assert.AreEqual(98765, ok.Content);
        }

        [TestMethod]
        public async Task GetUltimoPicking_LlamaAlServicioUnaVez()
        {
            A.CallTo(() => _servicio.LeerUltimoPickingAsync()).Returns(1);

            await _controller.GetUltimoPicking();

            A.CallTo(() => _servicio.LeerUltimoPickingAsync()).MustHaveHappenedOnceExactly();
        }

        // ----- Packing (1A.5) -----

        [TestMethod]
        public async Task GetPacking_PasaLosParametrosCorrectosAlServicio()
        {
            A.CallTo(() => _servicio.LeerPackingAsync(12345, 1))
                .Returns(new List<PackingDTO>());

            await _controller.GetPacking(12345, 1);

            A.CallTo(() => _servicio.LeerPackingAsync(12345, 1))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetPacking_DevuelveOkConLaListaDelServicio()
        {
            var lista = new List<PackingDTO>
            {
                new PackingDTO
                {
                    Número = 555555,
                    NºCliente = "15191",
                    Contacto = "0",
                    Direccion = "Calle Mayor 1",
                    CodPostal = "28001",
                    Poblacion = "Madrid",
                    NºProducto = "12345",
                    Descripcion = "Crema",
                    Tamaño = 500,
                    UnidadMedida = "ml",
                    Cantidad = 3,
                    CantidadCajas = 1,
                    Pasillo = "A", Fila = "01", Columna = "02",
                    Tipo = "NORMAL"
                }
            };
            A.CallTo(() => _servicio.LeerPackingAsync(A<int>.Ignored, A<int>.Ignored))
                .Returns(lista);

            var resultado = await _controller.GetPacking(555555, 1);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<PackingDTO>>));
            var ok = (OkNegotiatedContentResult<List<PackingDTO>>)resultado;
            Assert.AreEqual(555555, ok.Content[0].Número);
            Assert.AreEqual("12345", ok.Content[0].NºProducto);
        }

        [TestMethod]
        public async Task GetPacking_ListaVacia_DevuelveOkVacia()
        {
            A.CallTo(() => _servicio.LeerPackingAsync(A<int>.Ignored, A<int>.Ignored))
                .Returns(new List<PackingDTO>());

            var resultado = await _controller.GetPacking(99999);

            var ok = (OkNegotiatedContentResult<List<PackingDTO>>)resultado;
            Assert.AreEqual(0, ok.Content.Count);
        }

        // ----- ManifiestoAgencia (1A.8) -----

        [TestMethod]
        public void ManifiestoAgencia_SumaLosBultosYElReembolsoDeLosEnviosDelMismoCliente()
        {
            // Sugerencia 789 (Alfredo, 27/10/26): dos envíos de 1 bulto al 11121 (929302 y 929365) salían como 1 bulto porque
            // Bultos y Reembolso iban en el GROUP BY en vez de sumarse.
            string sql = InformesService.SQL_MANIFIESTO_AGENCIA;
            StringAssert.Contains(sql, "SUM(e.Bultos)");
            StringAssert.Contains(sql, "SUM(e.Reembolso)");
            string groupBy = sql.Substring(sql.IndexOf("GROUP BY", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(groupBy.IndexOf("bultos", StringComparison.OrdinalIgnoreCase) >= 0, "Bultos no puede ir en el GROUP BY");
            Assert.IsFalse(groupBy.IndexOf("reembolso", StringComparison.OrdinalIgnoreCase) >= 0, "Reembolso no puede ir en el GROUP BY");
        }

        [TestMethod]
        public void ManifiestoAgencia_TraeLaRutaDelPedidoAunqueSeaDeOtraEmpresa()
        {
            // Sugerencia 1257 (Alfredo, 13/11/26): la ruta sale del pedido del envío, que puede ser de la empresa 3
            // aunque el envío esté en la 1: se busca por número y la ruta entra en el GROUP BY.
            string sql = InformesService.SQL_MANIFIESTO_AGENCIA;
            StringAssert.Contains(sql, "p.Ruta Ruta");
            StringAssert.Contains(sql, "c.Número = e.Pedido");
            Assert.IsFalse(sql.Contains("c.Empresa = e.Empresa AND"), "El pedido no se filtra por la empresa del envío");
            string groupBy = sql.Substring(sql.IndexOf("GROUP BY", StringComparison.OrdinalIgnoreCase));
            StringAssert.Contains(groupBy, "p.Ruta");
        }

        [TestMethod]
        public void ManifiestoAgencia_ElRepartoPropioLlevaTambienLoPendienteDeDiasAnteriores()
        {
            // Sugerencia 1257 (Alfredo, 16/11/26): 250948 (18198, del 13/11) y 250907 (10571, del 12/11) seguían en la
            // furgoneta sin entregar y no salían en el manifiesto del 16/11. Solo la 14; las demás agencias, solo las del día.
            string sql = InformesService.SQL_MANIFIESTO_AGENCIA;
            StringAssert.Contains(sql, "CAST(e.Fecha AS DATE) = CAST(@Fecha AS DATE)");
            StringAssert.Contains(sql, "OR (e.agencia = 14");
            StringAssert.Contains(sql, "CAST(e.Fecha AS DATE) < CAST(@Fecha AS DATE)");
            StringAssert.Contains(sql, "DATEADD(day, -30, CAST(@Fecha AS DATE))");
            Assert.AreEqual(14, NestoAPI.Models.Constantes.Agencias.AGENCIA_REPARTO_PROPIO, "El 14 del SQL es el reparto propio");
        }

        [TestMethod]
        public async Task GetManifiestoAgencia_PasaLosParametrosCorrectosAlServicio()
        {
            DateTime fecha = new DateTime(2026, 4, 16);
            A.CallTo(() => _servicio.LeerManifiestoAgenciaAsync("1", 7, fecha))
                .Returns(new List<ManifiestoAgenciaDTO>());

            await _controller.GetManifiestoAgencia("1", 7, fecha);

            A.CallTo(() => _servicio.LeerManifiestoAgenciaAsync("1", 7, fecha))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetManifiestoAgencia_DevuelveOkConLaListaDelServicio()
        {
            var lista = new List<ManifiestoAgenciaDTO>
            {
                new ManifiestoAgenciaDTO
                {
                    Cliente = "15191", Contacto = "0", Nombre = "Peluquería ABC",
                    Direccion = "Calle Mayor 1", CodigoPostal = "28001",
                    Poblacion = "Madrid", Provincia = "Madrid", Bultos = 2,
                    Reembolso = 0m, TelefonoFijo = "915551234",
                    TelefonoMovil = "600000001", Observaciones = ""
                }
            };
            A.CallTo(() => _servicio.LeerManifiestoAgenciaAsync(A<string>.Ignored, A<int>.Ignored, A<DateTime>.Ignored))
                .Returns(lista);

            var resultado = await _controller.GetManifiestoAgencia("1", 7, new DateTime(2026, 4, 16));

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<ManifiestoAgenciaDTO>>));
            var ok = (OkNegotiatedContentResult<List<ManifiestoAgenciaDTO>>)resultado;
            Assert.AreEqual("15191", ok.Content[0].Cliente);
            Assert.AreEqual(2, ok.Content[0].Bultos);
        }

        // ----- PedidoCompra (1A.6) -----

        [TestMethod]
        public async Task GetPedidoCompra_PasaLosParametrosCorrectosAlServicio()
        {
            A.CallTo(() => _servicio.LeerPedidoCompraAsync("1", 123456))
                .Returns(new PedidoCompraInformeDTO { Id = 123456 });

            await _controller.GetPedidoCompra("1", 123456);

            A.CallTo(() => _servicio.LeerPedidoCompraAsync("1", 123456))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetPedidoCompra_CuandoExiste_DevuelveOkConElPedido()
        {
            var dto = new PedidoCompraInformeDTO
            {
                Id = 123456, Proveedor = "999", Nombre = "Amazon EU",
                Fecha = new DateTime(2026, 3, 31), PedidoValorado = true,
                Lineas = new List<LineaPedidoCompraInformeDTO>
                {
                    new LineaPedidoCompraInformeDTO
                    {
                        NuestraReferencia = "60000100", Descripcion = "Operaciones",
                        Cantidad = 1, PrecioUnitario = 100m, BaseImponible = 100m
                    }
                }
            };
            A.CallTo(() => _servicio.LeerPedidoCompraAsync(A<string>.Ignored, A<int>.Ignored))
                .Returns(dto);

            var resultado = await _controller.GetPedidoCompra("1", 123456);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<PedidoCompraInformeDTO>));
            var ok = (OkNegotiatedContentResult<PedidoCompraInformeDTO>)resultado;
            Assert.AreEqual(123456, ok.Content.Id);
            Assert.AreEqual(1, ok.Content.Lineas.Count);
            Assert.AreEqual(100m, ok.Content.Lineas[0].PrecioUnitario);
        }

        [TestMethod]
        public async Task GetPedidoCompra_CuandoNoExiste_DevuelveNotFound()
        {
            A.CallTo(() => _servicio.LeerPedidoCompraAsync(A<string>.Ignored, A<int>.Ignored))
                .Returns((PedidoCompraInformeDTO)null);

            var resultado = await _controller.GetPedidoCompra("1", 999999);

            Assert.IsInstanceOfType(resultado, typeof(NotFoundResult));
        }

        // ----- ExtractoProveedor (Nesto#349 Fase 2a) -----

        [TestMethod]
        public async Task GetExtractoProveedor_PasaLosParametrosCorrectosAlServicio()
        {
            DateTime desde = new DateTime(2026, 2, 1);
            DateTime hasta = new DateTime(2026, 2, 28);
            A.CallTo(() => _servicio.LeerExtractoProveedorAsync("1", "999", desde, hasta))
                .Returns(new List<ExtractoProveedorDTO>());

            await _controller.GetExtractoProveedor("1", "999", desde, hasta);

            A.CallTo(() => _servicio.LeerExtractoProveedorAsync("1", "999", desde, hasta))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetExtractoProveedor_DevuelveOkConLaListaDelServicio()
        {
            var lista = new List<ExtractoProveedorDTO>
            {
                new ExtractoProveedorDTO
                {
                    Id = 1, Fecha = new DateTime(2026, 2, 15),
                    Documento = "FRA100", DocumentoProveedor = "AMZ-INV-0001",
                    Concepto = "Factura Amazon",
                    Importe = 123.45M, ImportePendiente = 0M,
                    TipoApunte = "1", FormaPago = "TRN",
                    Delegacion = "ALG"
                }
            };
            A.CallTo(() => _servicio.LeerExtractoProveedorAsync(
                    A<string>.Ignored, A<string>.Ignored, A<DateTime>.Ignored, A<DateTime>.Ignored))
                .Returns(lista);

            var resultado = await _controller.GetExtractoProveedor(
                "1", "999", new DateTime(2026, 2, 1), new DateTime(2026, 2, 28));

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<ExtractoProveedorDTO>>));
            var ok = (OkNegotiatedContentResult<List<ExtractoProveedorDTO>>)resultado;
            Assert.AreEqual(1, ok.Content.Count);
            Assert.AreEqual("AMZ-INV-0001", ok.Content[0].DocumentoProveedor);
            Assert.AreEqual(123.45M, ok.Content[0].Importe);
        }

        [TestMethod]
        public async Task GetExtractoProveedor_CuandoServicioDevuelveListaVacia_DevuelveOkVacia()
        {
            A.CallTo(() => _servicio.LeerExtractoProveedorAsync(
                    A<string>.Ignored, A<string>.Ignored, A<DateTime>.Ignored, A<DateTime>.Ignored))
                .Returns(new List<ExtractoProveedorDTO>());

            var resultado = await _controller.GetExtractoProveedor(
                "1", "999", new DateTime(2026, 2, 1), new DateTime(2026, 2, 28));

            var ok = resultado as OkNegotiatedContentResult<List<ExtractoProveedorDTO>>;
            Assert.IsNotNull(ok);
            Assert.AreEqual(0, ok.Content.Count);
        }

        [TestMethod]
        [ExpectedException(typeof(InvalidOperationException))]
        public async Task GetExtractoProveedor_CuandoServicioLanzaExcepcion_LaPropaga()
        {
            A.CallTo(() => _servicio.LeerExtractoProveedorAsync(
                    A<string>.Ignored, A<string>.Ignored, A<DateTime>.Ignored, A<DateTime>.Ignored))
                .Throws(new InvalidOperationException("Error de BD"));

            await _controller.GetExtractoProveedor(
                "1", "999", new DateTime(2026, 2, 1), new DateTime(2026, 2, 28));
        }

        // ----- EtiquetasTienda (1A.12) -----

        [TestMethod]
        public async Task GetEtiquetasTienda_ParseaCsvYPasaListaAlServicio()
        {
            A.CallTo(() => _servicio.LeerEtiquetasTiendaAsync(A<List<string>>.Ignored))
                .Returns(new List<EtiquetasTiendaDTO>());

            await _controller.GetEtiquetasTienda("AAA001,BBB002, CCC003 ,,AAA001");

            A.CallTo(() => _servicio.LeerEtiquetasTiendaAsync(
                    A<List<string>>.That.Matches(l =>
                        l.Count == 3 && l[0] == "AAA001" && l[1] == "BBB002" && l[2] == "CCC003")))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetEtiquetasTienda_DevuelveOkConLaListaDelServicio()
        {
            var lista = new List<EtiquetasTiendaDTO>
            {
                new EtiquetasTiendaDTO
                {
                    ProductoId = "AAA001",
                    Nombre = "Champú profesional",
                    Tamanno = 500,
                    UnidadMedida = "ml",
                    PrecioProfesional = 10.50m,
                    Familia = "PELUQUERIA"
                }
            };

            A.CallTo(() => _servicio.LeerEtiquetasTiendaAsync(A<List<string>>.Ignored))
                .Returns(lista);

            var resultado = await _controller.GetEtiquetasTienda("AAA001");

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<EtiquetasTiendaDTO>>));
            var ok = (OkNegotiatedContentResult<List<EtiquetasTiendaDTO>>)resultado;
            Assert.AreEqual(1, ok.Content.Count);
            Assert.AreEqual("AAA001", ok.Content[0].ProductoId);
            Assert.AreEqual(10.50m, ok.Content[0].PrecioProfesional);
        }

        [TestMethod]
        public async Task GetEtiquetasTienda_ConProductosVacio_PasaListaVacia()
        {
            A.CallTo(() => _servicio.LeerEtiquetasTiendaAsync(A<List<string>>.Ignored))
                .Returns(new List<EtiquetasTiendaDTO>());

            var resultado = await _controller.GetEtiquetasTienda("");

            A.CallTo(() => _servicio.LeerEtiquetasTiendaAsync(
                    A<List<string>>.That.Matches(l => l.Count == 0)))
                .MustHaveHappenedOnceExactly();
            var ok = resultado as OkNegotiatedContentResult<List<EtiquetasTiendaDTO>>;
            Assert.IsNotNull(ok);
            Assert.AreEqual(0, ok.Content.Count);
        }

        [TestMethod]
        [ExpectedException(typeof(InvalidOperationException))]
        public async Task GetEtiquetasTienda_CuandoServicioLanzaExcepcion_LaPropaga()
        {
            A.CallTo(() => _servicio.LeerEtiquetasTiendaAsync(A<List<string>>.Ignored))
                .Throws(new InvalidOperationException("Error de BD"));

            await _controller.GetEtiquetasTienda("AAA001");
        }

        // ----- Informe de remesa (NestoAPI#353) -----

        private static RemesaInformeDTO RemesaDePrueba() => new RemesaInformeDTO
        {
            Numero = 10901,
            Fecha = new DateTime(2026, 7, 23),
            Empresa = "Nueva Visión, S.A.",
            Banco = "La Caixa",
            IbanAbono = "ES0621006273900200063554",
            Efectos = new List<RemesaInformeEfectoDTO>
            {
                new RemesaInformeEfectoDTO
                {
                    Cliente = "10714", Nombre = "SUSANA DE CASTRO GARCIA", Documento = "NV2612516",
                    Iban = "ES3700495297402795209561", Importe = 35.44m,
                    FechaCargo = new DateTime(2026, 7, 23)
                }
            }
        };

        [TestMethod]
        public async Task GetRemesa_PasaLosParametrosYDevuelveOkConLaRemesa()
        {
            A.CallTo(() => _servicio.LeerRemesaAsync("1", 10901)).Returns(RemesaDePrueba());

            var resultado = await _controller.GetRemesa("1", 10901);

            A.CallTo(() => _servicio.LeerRemesaAsync("1", 10901)).MustHaveHappenedOnceExactly();
            var ok = resultado as OkNegotiatedContentResult<RemesaInformeDTO>;
            Assert.IsNotNull(ok);
            Assert.AreEqual(10901, ok.Content.Numero);
            Assert.AreEqual("ES0621006273900200063554", ok.Content.IbanAbono);
            Assert.AreEqual(1, ok.Content.Efectos.Count);
        }

        [TestMethod]
        public async Task GetRemesa_RemesaInexistente_DevuelveNotFound()
        {
            A.CallTo(() => _servicio.LeerRemesaAsync(A<string>.Ignored, A<int>.Ignored))
                .Returns((RemesaInformeDTO)null);

            var resultado = await _controller.GetRemesa("1", 99999);

            Assert.IsInstanceOfType(resultado, typeof(NotFoundResult));
        }

        [TestMethod]
        public async Task GetRemesaPdf_DevuelvePdfConContentTypeCorrecto()
        {
            A.CallTo(() => _servicio.LeerRemesaAsync("1", 10901)).Returns(RemesaDePrueba());

            var respuesta = await _controller.GetRemesaPdf("1", 10901);

            Assert.AreEqual(System.Net.HttpStatusCode.OK, respuesta.StatusCode);
            Assert.AreEqual("application/pdf", respuesta.Content.Headers.ContentType.MediaType);
            byte[] bytes = await respuesta.Content.ReadAsByteArrayAsync();
            Assert.IsTrue(bytes.Length > 0, "El PDF debe tener contenido");
            Assert.AreEqual(0x25, bytes[0]); // firma %PDF
        }

        [TestMethod]
        public async Task GetRemesaPdf_RemesaInexistente_DevuelveNotFound()
        {
            A.CallTo(() => _servicio.LeerRemesaAsync(A<string>.Ignored, A<int>.Ignored))
                .Returns((RemesaInformeDTO)null);

            var respuesta = await _controller.GetRemesaPdf("1", 99999);

            Assert.AreEqual(System.Net.HttpStatusCode.NotFound, respuesta.StatusCode);
        }

        // ----- ELMAH 30/11/26: resumen de ventas de 01/01 a 30/11/2026 (solo facturas), tiempo de espera a los 30,5 s y 500 pelado -----

        private static Exception TiempoDeEsperaDeSql()
            => new System.Data.Entity.Core.EntityCommandExecutionException("Error al ejecutar la definición del comando.",
                new Exception("envuelta", NestoAPI.Tests.Infrastructure.SqlExceptionsDePrueba.Crear(-2)));

        [TestMethod]
        public async Task GetResumenVentasPdf_SiSeAgotaElTiempoDeEspera_MensajeDeUstedY503()
        {
            A.CallTo(() => _servicio.LeerResumenVentasAsync(A<DateTime>._, A<DateTime>._, A<bool>._)).ThrowsAsync(TiempoDeEsperaDeSql());

            var ex = await Assert.ThrowsExceptionAsync<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(() =>
                _controller.GetResumenVentasPdf(new DateTime(2026, 1, 1), new DateTime(2026, 11, 30), true));

            Assert.AreEqual("El informe está tardando más de lo normal: vuelva a pedirlo en un momento o acorte el periodo.", ex.Message);
            Assert.AreEqual(System.Net.HttpStatusCode.ServiceUnavailable, ex.StatusCode);
            Assert.IsTrue(ex.RegistrarEnLog, "Sigue yendo a ELMAH");
            Assert.IsTrue(InformesService.EsTiempoDeEspera(ex), "Con el error de SQL dentro");
        }

        [TestMethod]
        public async Task GetResumenVentas_SiSeAgotaElTiempoDeEspera_ElMismoMensaje()
        {
            A.CallTo(() => _servicio.LeerResumenVentasAsync(A<DateTime>._, A<DateTime>._, A<bool>._)).ThrowsAsync(TiempoDeEsperaDeSql());

            var ex = await Assert.ThrowsExceptionAsync<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(() =>
                _controller.GetResumenVentas(new DateTime(2026, 1, 1), new DateTime(2026, 11, 30), true));

            Assert.AreEqual(InformesController.MENSAJE_INFORME_TARDA, ex.Message);
        }

        [TestMethod]
        public async Task GetResumenVentasPdf_OtroError_SaleTalCual()
        {
            var otro = new InvalidOperationException("otra cosa");
            A.CallTo(() => _servicio.LeerResumenVentasAsync(A<DateTime>._, A<DateTime>._, A<bool>._)).ThrowsAsync(otro);

            var ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                _controller.GetResumenVentasPdf(new DateTime(2026, 1, 1), new DateTime(2026, 11, 30), true));

            Assert.AreSame(otro, ex);
        }

        [TestMethod]
        public void EsTiempoDeEspera_SqlMenos2OWin32_258_EnLaCadena_YNadaMas()
        {
            Assert.IsTrue(InformesService.EsTiempoDeEspera(TiempoDeEsperaDeSql()));
            Assert.IsTrue(InformesService.EsTiempoDeEspera(new Exception("x",
                new System.ComponentModel.Win32Exception(258, "Tiempo de espera de la operación de espera agotado"))));
            Assert.IsFalse(InformesService.EsTiempoDeEspera(new Exception("x", NestoAPI.Tests.Infrastructure.SqlExceptionsDePrueba.Crear(1205))));
            Assert.IsFalse(InformesService.EsTiempoDeEspera(new Exception("x", new System.ComponentModel.Win32Exception(5))));
            Assert.IsFalse(InformesService.EsTiempoDeEspera(null));
        }

        [TestMethod]
        public async Task ConTiempoDeEspera_LoSubeSoloDuranteLaConsulta_YLoDejaComoEstaba()
        {
            int? actual = null;   // el de EF por defecto (30 s)
            int? durante = 0;

            int resultado = await InformesService.ConTiempoDeEsperaAsync(() => actual, t => actual = t, InformesService.TIEMPO_ESPERA_RESUMEN_VENTAS,
                () => { durante = actual; return Task.FromResult(5); });

            Assert.AreEqual(5, resultado);
            Assert.AreEqual(120, durante);
            Assert.IsNull(actual, "El resto del contexto sigue con el suyo");
        }

        [TestMethod]
        public async Task ConTiempoDeEspera_SiFallaTambienLoRestaura_YNoBajaUnoMayor()
        {
            int? actual = 300;
            int? durante = 0;

            _ = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => InformesService.ConTiempoDeEsperaAsync<int>(() => actual, t => actual = t, 120,
                () => { durante = actual; throw new InvalidOperationException("falla"); }));

            Assert.AreEqual(300, durante, "Uno mayor no se baja");
            Assert.AreEqual(300, actual);
        }

        // ----- Sugerencia 1533 (01/12/26): Unión Láser aparte -----

        [TestMethod]
        public async Task GetResumenVentas_SinSepararUnionLaser_NoLeeLaParteDeUnionLaserYDevuelveElOficial()
        {
            var lista = new List<ResumenVentasDTO> { new ResumenVentasDTO { Grupo = "FAC", Vendedor = "AM", VtaNV = 10m, VtaTotal = 10m } };
            A.CallTo(() => _servicio.LeerResumenVentasAsync(A<DateTime>.Ignored, A<DateTime>.Ignored, A<bool>.Ignored)).Returns(lista);

            var resultado = await _controller.GetResumenVentas(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), true);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<ResumenVentasDTO>>));
            Assert.AreSame(lista, ((OkNegotiatedContentResult<List<ResumenVentasDTO>>)resultado).Content);
            A.CallTo(() => _servicio.LeerResumenVentasUnionLaserAsync(A<DateTime>.Ignored, A<DateTime>.Ignored, A<bool>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task GetResumenVentas_SepararUnionLaser_DevuelveElOficialYLaSeparacion()
        {
            DateTime desde = new DateTime(2026, 11, 1), hasta = new DateTime(2026, 11, 30);
            A.CallTo(() => _servicio.LeerResumenVentasAsync(desde, hasta, false))
                .Returns(new List<ResumenVentasDTO> { new ResumenVentasDTO { Grupo = "FAC", Vendedor = "AM ", VtaNV = 1000m, VtaCV = 800m, VtaTotal = 200m } });
            A.CallTo(() => _servicio.LeerResumenVentasUnionLaserAsync(desde, hasta, false))
                .Returns(new List<VentaUnionLaserDTO>
                {
                    new VentaUnionLaserDTO { Vendedor = "AM", Grupo = "FAC", Anterior = false, Venta = 400m },
                    new VentaUnionLaserDTO { Vendedor = "AM", Grupo = "FAC", Anterior = true, Venta = 100m }
                });

            var resultado = await _controller.GetResumenVentas(desde, hasta, false, separarUnionLaser: true);

            var fila = ((OkNegotiatedContentResult<List<ResumenVentasUnionLaserDTO>>)resultado).Content.Single();
            Assert.AreEqual(1000m, fila.VtaNV, "El oficial, sin tocar");
            Assert.AreEqual(600m, fila.AnnoActual);
            Assert.AreEqual(700m, fila.AnnoAnterior);
            Assert.AreEqual(-100m, fila.DiferenciaEuros);
            Assert.AreEqual(300m, fila.UnionLaserDiferencia);
        }

        [TestMethod]
        public async Task GetResumenVentas_SepararUnionLaserAntesDe2022_Da400()
        {
            A.CallTo(() => _servicio.LeerResumenVentasAsync(A<DateTime>.Ignored, A<DateTime>.Ignored, A<bool>.Ignored)).Returns(new List<ResumenVentasDTO>());

            try
            {
                await _controller.GetResumenVentas(new DateTime(2021, 1, 1), new DateTime(2021, 12, 31), true, separarUnionLaser: true);
                Assert.Fail("Debía lanzar");
            }
            catch (NestoAPI.Infraestructure.Exceptions.NestoBusinessException ex)
            {
                Assert.AreEqual(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
                Assert.AreEqual(InformesController.MENSAJE_UNION_LASER_ANTES_2022, ex.Message);
            }
            A.CallTo(() => _servicio.LeerResumenVentasUnionLaserAsync(A<DateTime>.Ignored, A<DateTime>.Ignored, A<bool>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task GetResumenVentasPdf_SepararUnionLaser_DevuelvePdfYLeeLaParteDeUnionLaser()
        {
            DateTime desde = new DateTime(2026, 11, 1), hasta = new DateTime(2026, 11, 30);
            A.CallTo(() => _servicio.LeerResumenVentasAsync(desde, hasta, true))
                .Returns(new List<ResumenVentasDTO> { new ResumenVentasDTO { Grupo = "FAC", Vendedor = "AM", NombreVendedor = "Ana", VtaNV = 1000m, VtaTotal = 1000m } });
            A.CallTo(() => _servicio.LeerResumenVentasUnionLaserAsync(desde, hasta, true)).Returns(new List<VentaUnionLaserDTO>());

            var respuesta = await _controller.GetResumenVentasPdf(desde, hasta, true, separarUnionLaser: true);

            Assert.AreEqual("application/pdf", respuesta.Content.Headers.ContentType.MediaType);
            A.CallTo(() => _servicio.LeerResumenVentasUnionLaserAsync(desde, hasta, true)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetResumenVentasPdf_SinSepararUnionLaser_NoLeeLaParteDeUnionLaser()
        {
            A.CallTo(() => _servicio.LeerResumenVentasAsync(A<DateTime>.Ignored, A<DateTime>.Ignored, A<bool>.Ignored)).Returns(new List<ResumenVentasDTO>());

            await _controller.GetResumenVentasPdf(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), true);

            A.CallTo(() => _servicio.LeerResumenVentasUnionLaserAsync(A<DateTime>.Ignored, A<DateTime>.Ignored, A<bool>.Ignored)).MustNotHaveHappened();
        }
    }
}
